using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nullean.Plumb;

public static partial class ModuleMapping
{
	/// <summary>The group every module and slice is mapped in. The generated <c>MapModules()</c> calls this.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static RouteGroupBuilder MapModuleGroup(this IEndpointRouteBuilder app, string prefix)
	{
		var group = app.MapGroup(prefix);
		var paths = app.ServiceProvider.GetRequiredService<ModulePaths>();
		_ = group.AddEndpointFilter((context, next) =>
		{
			ModuleRoutes.Use(paths);
			return next(context);
		});
		return group;
	}

	/// <summary>Maps one module. The generated <c>MapModules()</c> calls this for every module it found.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static RouteGroupBuilder MapModule<T, TId, TService>(
		this IEndpointRouteBuilder app,
		Module<T, TId, TService> module,
		EntityShape<T, TId> shape
	) where T : class where TId : notnull where TService : class
	{
		var services = app.ServiceProvider;
		var representations = services.GetServices<IRepresentation>().OrderBy(r => r.Preference).ToArray();
		if (representations.Length == 0)
			throw new InvalidOperationException("Nothing would answer: call AddModules().AddJson() and/or .AddHtml().");

		if (representations.Any(r => r is JsonRepresentation))
			JsonRepresentation.EnsureResolvable<T>(services, module.GetType());
		var group = app.MapGroup(module.Pattern);
		new ModuleMapper<T, TId, TService>(module, shape, group, representations, services).Map();

		foreach (var (type, configure) in services.GetRequiredService<PlumbOptions>().Groups)
		{
			if (type == module.GetType())
				configure(group);
		}
		return group;
	}
}

internal sealed partial class ModuleMapper<T, TId, TService>(
	Module<T, TId, TService> module,
	EntityShape<T, TId> shape,
	RouteGroupBuilder group,
	IRepresentation[] representations,
	IServiceProvider services
) where T : class where TId : notnull where TService : class
{
	private readonly ModuleBuilder<T, TId, TService> _f = module.Build();
	private readonly bool _hasStore = services.GetService<IServiceProviderIsService>()?.IsService(typeof(IIdempotencyStore)) ?? true;
	private readonly IRepresentation[] _forms = [.. representations.Where(r => r.HandlesForms)];
	private readonly bool _describe = representations.Any(r => r is JsonRepresentation);
	private readonly bool _validates = services.GetService<PlumbOptions>()?.ValidateRoutes == true;
	private const string Validate = "/_validate";
	private readonly string _tag = typeof(T).Name;
	private readonly ModulePaths _paths = services.GetRequiredService<ModulePaths>();
	private readonly DescribedTypes _described = services.GetRequiredService<DescribedTypes>();
	private readonly ModuleKey<TId> _key = new(shape.Key, module.Pattern, module.GetType());

	public void Map()
	{
		if (_f.Update.HasCall && _f.Show.Call is null)
			throw new InvalidOperationException($"{module.GetType().Name} declares Update without Show: an update starts from the stored value.");
		if (_f.Patch.HasCall && _f.Show.Call is null)
			throw new InvalidOperationException($"{module.GetType().Name} declares Patch without Show: a patch is merged into the stored value.");

		var named = new (string Name, Operation Declared)[]
		{
			(ModuleRequest.Create, _f.Create),
			(ModuleRequest.Update, _f.Update),
			(ModuleRequest.Patch, _f.Patch),
			(ModuleRequest.Delete, _f.Delete)
		}.Concat(_f.Actions.Select(a => (a.Name, Declared: (Operation)a))).Concat(_f.Downloads.Select(d => (d.Name, Declared: (Operation)d)));
		var guards = named.ToDictionary(o => o.Name, o => new OperationGuard { Allows = o.Declared.Allows, Policy = o.Declared.Policy });
		var needsItem = guards.Values.Any(g => g.Allows is not null || g.Policy is not null) || _f.VersionOf is not null;
		if (needsItem && _f.Show.Call is null)
			throw new InvalidOperationException($"{module.GetType().Name} declares When, Authorize or Version without Show, which is what loads the item.");

		var once = new Operation[] { _f.Create }.Concat(_f.Actions.Where(a => a is not UploadAction<T, TId, TService>)).Any(Once);
		if (once && !_hasStore)
			throw new InvalidOperationException($"{module.GetType().Name} honours Idempotency-Key and no IIdempotencyStore is registered.");

		var moduleType = module.GetType();
		var pattern = module.Pattern;
		var operations = new ModuleOperations(
			_f.Create.HasCall && _f.Create.Replacement is null,
			_f.Update.HasCall && _f.Update.Replacement is null,
			_f.Delete.HasCall && _f.Delete.Replacement is null,
			[.. _f.Actions.Where(a => !a.OnCollection && a is ItemAction<T, TId, TService>).Select(a => a.Name)],
			[.. _f.Actions.Where(a => a.OnCollection).Select(a => a.Name)]
		)
		{
			BulkActions = [.. _f.Actions.OfType<ItemAction<T, TId, TService>>().Where(a => a.IsBulk && a.Call is not null).Select(a => a.Name)],
			InputActions = _f
				.Actions
				.Where(a => a.InputParameter is not null && a is not UploadAction<T, TId, TService>)
				.ToDictionary(a => a.Name, a => a.InputParameter!.ParameterType),
			Uploads = [.. _f.Actions.OfType<UploadAction<T, TId, TService>>().Where(a => a.Call is not null && a.OffersForm).Select(a => a.Name)],
			Import = _f.Import.HasCall && _f.Create.Call is not null && !_key.Parents,
			UploadRoutes = [.. _f.Actions.OfType<UploadAction<T, TId, TService>>().Where(a => a.Call is not null).Select(a => a.Name)],
			Downloads = [.. _f.Downloads.Where(d => d.Call is not null && d.Replacement is null).Select(d => d.Name)]
		};
		var query = Replaced(_f.List) || !_f.List.HasCall ? [] : _f.List.Parameters?.Invoke(services) ?? [];
		((IEndpointConventionBuilder)group).Finally(endpoint =>
		{
			if (endpoint is not RouteEndpointBuilder route)
				return;
			var raw = route.RoutePattern.RawText ?? "";
			var literal = raw.IndexOf('{') is var brace and >= 0 ? raw[..brace] : raw;
			// a pattern with parameters of its own cannot also be a later segment, so it is looked for in the whole route
			var at = (pattern.Contains('{', StringComparison.Ordinal) ? raw : literal).LastIndexOf(pattern, StringComparison.Ordinal);
			var basePath = at < 0 ? pattern : raw[..(at + pattern.Length)];
			if (endpoint.Metadata.OfType<OperationName>().LastOrDefault() is { } operation && guards.TryGetValue(operation.Name, out var guard))
			{
				var anonymous = endpoint.Metadata.OfType<IAllowAnonymous>().Any();
				guard.Authorize = anonymous ? [] : [.. endpoint.Metadata.OfType<IAuthorizeData>()];
				guard.Policies = anonymous ? [] : [.. endpoint.Metadata.OfType<AuthorizationPolicy>()];
			}
			endpoint.Metadata.Add(new ModuleEndpoint(moduleType, basePath, operations)
			{
				Guards = guards,
				// a resource with no id and nothing to show has no address for a row to link to
				Item = typeof(TId) == typeof(Singleton) && _f.Show.Call is null && _f.Show.Replacement is null ? null : item => _key.Item(shape.Id((T)item)),
				Query = query
			});
			_paths[moduleType] = basePath;
			_paths.Linkable[moduleType] = (_f.List.HasCall || _f.List.Replacement is not null, _f.Show.Call is not null || _f.Show.Replacement is not null);
		});
		foreach (var configure in _f.GroupConventions)
			configure(group);

		MapList();
		MapCreate();
		MapShow();
		MapUpdate();
		MapPatch();
		MapDelete();
		foreach (var action in _f.Actions)
			MapAction(action);
		foreach (var download in _f.Downloads)
			MapDownload(download);
		MapEvents();
		MapImport();
		MapSitemap();
		MapSeed();
		MapPersonalData();
		foreach (var custom in _f.CustomRoutes)
			custom(group);
	}

	// ---- operations

	private void MapList()
	{
		var list = _f.List;
		if (Replaced(list) || !list.HasCall)
			return;
		if (list.IsPaged)
			_described.Paged<T>();
		if (list.Stream is not null)
			_described.List<T>();
		if (_describe)
			foreach (var parameter in list.Parameters?.Invoke(services) ?? [])
				parameter.Register?.Invoke(_described);
		var listHandler = Handler(false, async (context, representation) =>
		{
			if (list.Reader is not null)
				context.Response.Headers["Accept-Query"] = "\"application/json\"";
			object? query = null;
			if (list.Reader is { } read)
			{
				(query, var violations) = read(context);
				if (violations.Any(v => v.Severity == Severity.Error))
				{
					await representation.WriteAsync(context, new Reply<T>.Rejected(violations, null, null)).ConfigureAwait(false);
					return;
				}
			}
			if (list.Stream is { } stream)
			{
				var items = stream(Service(context), query, Request(context));
				Cached(context, list);
				await representation.WriteAsync(context, new Reply<T>.Streamed(items)).ConfigureAwait(false);
				return;
			}
			var page = await list.Call!(Service(context), query, Request(context)).ConfigureAwait(false);
			Cached(context, list);
			if (list.IsPaged)
				ListLinks.Write(context, page);
			await representation.WriteAsync(
				context,
				new Reply<T>.Listed(page.Items) { Paged = list.IsPaged, Next = page.Next, Previous = page.Previous, Total = page.Total, Jump = page.Jump }
			).ConfigureAwait(false);
		});
		Described(
			list,
			"GET",
			"",
			listHandler,
			id: false,
			accepts: null,
			answer: new Answer(StatusCodes.Status200OK, list.IsPaged ? typeof(Paged<T>) : typeof(IReadOnlyList<T>)),
			errors: list.Reader is null ? [] : [StatusCodes.Status400BadRequest],
			query: list.Parameters?.Invoke(services)
		);
		// the same list asked with its query record as a JSON body, for a query that does not fit an address
		if (list.Reader is not null)
			_ = Add(list, "QUERY", "", QueryBody.Read(listHandler)).WithMetadata(new ExcludeFromDescriptionAttribute());
	}

	private static RequestContext Request(HttpContext context) => ModuleRequest.Of(context);

	private void MapShow()
	{
		if (Replaced(_f.Show) || _f.Show.Call is not { } call)
			return;
		Described(
			_f.Show,
			"GET",
			_key.ItemTemplate,
			Handler(false, async (context, representation) =>
			{
				if (!_key.TryRead(context, out var id) || await call(Service(context), id, Request(context)).ConfigureAwait(false) is not { } item)
				{
					await NotFound(context, representation).ConfigureAwait(false);
					return;
				}
				if (!await Permitted(context, representation, _f.Show, item).ConfigureAwait(false))
					return;
				Tag(context, item);
				Cached(context, _f.Show);
				if (NotModified(context))
				{
					context.Response.StatusCode = StatusCodes.Status304NotModified;
					return;
				}
				await representation.WriteAsync(context, new Reply<T>.Shown(item)).ConfigureAwait(false);
			}),
			id: true,
			accepts: null,
			answer: new Answer(StatusCodes.Status200OK, typeof(T)),
			errors: [StatusCodes.Status404NotFound]
		);
	}

	private void MapCreate()
	{
		if (Replaced(_f.Create) || _f.Create.Call is not { } call)
			return;

		if (_forms.Length > 0)
		{
			Page(_f.Create, "/new", Handler(true, (context, representation) => representation.WriteAsync(context, new Reply<T>.Editing(null, New(context)))));
		}

		if (_validates)
		{
			Alias(_f.Create, Validate, Handler(false, async (context, representation) =>
			{
				if (await Read<T>(context, representation, null).ConfigureAwait(false) is not { } bound)
					return;
				bound = Placed(context, bound);
				var violations = Check(context, bound, set => set.Validate(bound.Value!, TimeProviderOf(context)));
				await representation.WriteAsync(context, new Reply<T>.Checked(bound.Value!, violations, New(context))).ConfigureAwait(false);
			}));
		}

		Described(
			_f.Create,
			"POST",
			"",
			Handler(
				false,
				async (context, representation) =>
				{
					if (await Read<T>(context, representation, null).ConfigureAwait(false) is not { } bound)
						return;
					bound = Placed(context, bound);
					var target = New(context);
					if (await Redisplayed(context, representation, bound, bound.Value!, target).ConfigureAwait(false))
						return;
					var violations = Check(context, bound, set => set.Validate(bound.Value!, TimeProviderOf(context)));
					if (await Rejected(context, representation, violations, bound.Value, target).ConfigureAwait(false))
						return;

					var result = await Guard(
						context,
						representation,
						bound.Value,
						target,
						() => call(Service(context), bound.Value!, Request(context))
					).ConfigureAwait(false);
					if (result is not { } outcome)
						return;
					if (outcome.Value is not T created)
					{
						await NotFound(context, representation).ConfigureAwait(false);
						return;
					}
					var location = ModulePath(context) + _key.Item(shape.Id(created));
					Tag(context, created);
					await Publish(context, ChangeKind.Created, Format(shape.Id(created)), created).ConfigureAwait(false);
					await representation.WriteAsync(context, new Reply<T>.Created(created, location, [.. violations, .. outcome.Notices])).ConfigureAwait(
						false
					);
				},
				Once(_f.Create)
			),
			id: false,
			accepts: BodyShape<T>.Parameter,
			answer: new Answer(StatusCodes.Status201Created, typeof(T), Noticed: true),
			errors: [StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType]
		);
	}

	// what is created under another record takes its part of the key from the path
	private Bound<T> Placed(HttpContext context, Bound<T> bound)
	{
		if (!_key.Parents)
			return bound;
		// parsed before this ran, so it can be placed
		_ = _key.TryPlace(context, shape.Id(bound.Value!), out var placed);
		return bound with { Value = shape.WithId(bound.Value!, placed) };
	}

	private void MapUpdate()
	{
		if (Replaced(_f.Update) || _f.Update.Call is not { } call || _f.Show.Call is not { } find)
			return;

		var handler = Handler(false, async (context, representation) =>
		{
			if (!_key.TryRead(context, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (!await Permitted(context, representation, _f.Update, current).ConfigureAwait(false))
				return;
			var (fresh, expected) = await Precondition(context, representation, current).ConfigureAwait(false);
			if (!fresh)
				return;
			if (await Read(context, representation, current).ConfigureAwait(false) is not { } bound)
				return;
			var next = shape.WithId(bound.Value!, id);
			var target = Existing(context, id) with { Version = expected };
			if (await Redisplayed(context, representation, bound, next, target).ConfigureAwait(false))
				return;
			// Check rather than Validate: the rules about a change see what it was before
			var violations = Check(context, bound, set => set.Check(current, next, TimeProviderOf(context)));
			if (await Rejected(context, representation, violations, next, target).ConfigureAwait(false))
				return;

			var request = Request(context) with { ExpectedVersion = expected };
			var result = await Guard(context, representation, next, target, () => call(Service(context), id, next, request)).ConfigureAwait(false);
			if (result is not { } outcome)
				return;
			if (outcome.Value is null)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (outcome.Value is T changed)
				Tag(context, changed);
			await Publish(context, ChangeKind.Updated, Format(id), outcome.Value as T).ConfigureAwait(false);
			await representation.WriteAsync(context, new Reply<T>.Changed(outcome.Value, target.Action, [.. violations, .. outcome.Notices])).ConfigureAwait(
				false
			);
		});

		Described(
			_f.Update,
			"PUT",
			_key.ItemTemplate,
			handler,
			id: true,
			accepts: BodyShape<T>.Parameter,
			answer: new Answer(StatusCodes.Status200OK, typeof(T), Noticed: true),
			errors: [
				StatusCodes.Status400BadRequest,
				StatusCodes.Status404NotFound,
				StatusCodes.Status409Conflict,
				StatusCodes.Status415UnsupportedMediaType,
				.. Preconditions
			]
		);

		if (_validates)
		{
			// no version: nothing is overwritten by asking
			Alias(_f.Update, _key.ItemTemplate + Validate, Handler(false, async (context, representation) =>
			{
				if (!_key.TryRead(context, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
				{
					await NotFound(context, representation).ConfigureAwait(false);
					return;
				}
				if (!await Permitted(context, representation, _f.Update, current).ConfigureAwait(false))
					return;
				if (await Read(context, representation, current).ConfigureAwait(false) is not { } bound)
					return;
				var next = shape.WithId(bound.Value!, id);
				var violations = Check(context, bound, set => set.Check(current, next, TimeProviderOf(context)));
				await representation.WriteAsync(context, new Reply<T>.Checked(next, violations, Existing(context, id))).ConfigureAwait(false);
			}));
		}

		if (_forms.Length == 0)
			return;
		Alias(_f.Update, _key.ItemTemplate, handler);
		Page(_f.Update, _key.ItemTemplate + "/edit", Handler(true, async (context, representation) =>
		{
			if (!_key.TryRead(context, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (!await Permitted(context, representation, _f.Update, current).ConfigureAwait(false))
				return;
			var target = Existing(context, id) with { Version = _f.VersionOf?.Invoke(current) };
			await representation.WriteAsync(context, new Reply<T>.Editing(current, target)).ConfigureAwait(false);
		}));
	}

	private void MapDelete()
	{
		if (Replaced(_f.Delete) || _f.Delete.Call is not { } call)
			return;
		var handler = Handler(false, async (context, representation) =>
		{
			if (!_key.TryRead(context, out var id))
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			var request = Request(context);
			if (_f.Delete.Allows is not null || _f.Delete.Policy is not null || _f.VersionOf is not null)
			{
				if (await _f.Show.Call!(Service(context), id, request).ConfigureAwait(false) is not { } current)
				{
					await NotFound(context, representation).ConfigureAwait(false);
					return;
				}
				if (!await Permitted(context, representation, _f.Delete, current).ConfigureAwait(false))
					return;
				var (fresh, expected) = await Precondition(context, representation, current).ConfigureAwait(false);
				if (!fresh)
					return;
				request = request with { ExpectedVersion = expected };
			}
			var target = new FormTarget(ModulePath(context), Existing(context, id).Action, false);
			if (await Guard<T>(context, representation, null, target, () => call(Service(context), id, request)).ConfigureAwait(false) is not { } outcome)
				return;
			if (outcome.Value is null or false)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			await Publish(context, ChangeKind.Deleted, Format(id), null).ConfigureAwait(false);
			await representation.WriteAsync(context, new Reply<T>.Removed(ModulePath(context))).ConfigureAwait(false);
		});
		Described(
			_f.Delete,
			"DELETE",
			_key.ItemTemplate,
			handler,
			id: true,
			accepts: null,
			answer: new Answer(StatusCodes.Status204NoContent, null),
			errors: [StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, .. Preconditions]
		);
		if (_forms.Length == 0)
			return;
		// a browser form can only GET and POST
		Alias(_f.Delete, _key.ItemTemplate + "/delete", handler);
		if (_f.Show.Call is not { } find)
			return;
		Page(_f.Delete, _key.ItemTemplate + "/delete", Handler(true, async (context, representation) =>
		{
			if (!_key.TryRead(context, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (!await Permitted(context, representation, _f.Delete, current).ConfigureAwait(false))
				return;
			var item = Existing(context, id);
			var target = item with { Action = item.Cancel + "/delete", Version = _f.VersionOf?.Invoke(current) };
			await representation.WriteAsync(context, new Reply<T>.Confirming(current, target)).ConfigureAwait(false);
		}));
	}

	private void MapAction(ActionOperation<TId, TService> action)
	{
		if (action.Replacement is { } replacement)
		{
			replacement(group);
			return;
		}
		if (action is UploadAction<T, TId, TService> upload)
		{
			MapUpload(upload);
			return;
		}
		var onCollection = action.OnCollection;
		var template = onCollection ? "/" + action.Name : _key.ItemTemplate + "/" + action.Name;

		var once = Once(action);
		var handler = action switch
		{
			CollectionAction<TId, TService> { Call: { } call } =>
				Handler(
					false,
					async (context, representation) => await Complete(
						context,
						representation,
						ModulePath(context),
						() => call(Service(context), Request(context)),
						action.Name,
						null
					).ConfigureAwait(false),
					once
				),
			ItemAction<T, TId, TService> { Call: { } call } =>
				Handler(
					false,
					async (context, representation) =>
					{
						if (!_key.TryRead(context, out var id))
						{
							await NotFound(context, representation).ConfigureAwait(false);
							return;
						}
						if (!await PermittedFor(context, representation, action, id).ConfigureAwait(false))
							return;
						await Complete(
							context,
							representation,
							Existing(context, id).Action,
							() => call(Service(context), id, Request(context)),
							action.Name,
							Format(id)
						).ConfigureAwait(false);
					},
					once
				),
			IInputAction<TId, TService> input =>
				Handler(false, (context, representation) => input.RunAsync(new InputRunner(this, context, representation, action)), once),
			_ => throw new InvalidOperationException($"{module.GetType().Name}: the action '{action.Name}' has no call. Give it one with Use or UseAsync.")
		};

		var answer = action.StartsJob ? new Answer(StatusCodes.Status202Accepted, null) : AnswerOf(action.Returns);
		List<int> errors = [StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict];
		// an item may not be there; a collection action says so only with what it returns
		if (!onCollection || action.Returns != typeof(void))
			errors.Add(StatusCodes.Status404NotFound);
		if (action.InputParameter is not null)
			errors.Add(StatusCodes.Status415UnsupportedMediaType);
		Described(action, "POST", template, handler, id: !onCollection, accepts: action.InputParameter, answer, [.. errors]);

		if (action is ItemAction<T, TId, TService> bulk)
			MapBulk(bulk);

		if (_validates && action is IInputAction<TId, TService> checkedInput)
		{
			Alias(
				action,
				template + Validate,
				Handler(false, (context, representation) => checkedInput.RunAsync(new InputRunner(this, context, representation, action, validateOnly: true)))
			);
		}
	}

	private sealed class InputRunner(
		ModuleMapper<T, TId, TService> mapper,
		HttpContext context,
		IRepresentation representation,
		ActionOperation<TId, TService> action,
		bool validateOnly = false
	) : IInputRunner<TId, TService>
	{
		public bool PreferAsync => AsyncOperations.Prefers(context.Request);

		public async Task RunAsync<TInput>(Func<TService, TId, TInput, RequestContext, ValueTask<object?>> call) where TInput : class
		{
			if (!mapper._key.TryRead(context, out var id))
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (!await mapper.PermittedFor(context, representation, action, id).ConfigureAwait(false))
				return;
			if (await mapper.Read<TInput>(context, representation, null).ConfigureAwait(false) is not { } bound)
				return;
			var item = mapper.Existing(context, id).Action;
			var target = new FormTarget($"{item}/{action.Name}", item, false);
			if (validateOnly)
			{
				var found = Check(context, bound, set => set.Validate(bound.Value!, TimeProviderOf(context)));
				await representation.WriteAsync(context, new Reply<TInput>.Checked(bound.Value!, found, target)).ConfigureAwait(false);
				return;
			}
			if (await Redisplayed(context, representation, bound, bound.Value!, target).ConfigureAwait(false))
				return;
			var violations = Check(context, bound, set => set.Validate(bound.Value!, TimeProviderOf(context)));
			if (await Rejected(context, representation, violations, bound.Value, target).ConfigureAwait(false))
				return;
			await Complete(
				context,
				representation,
				item,
				() => call(Service(context), id, bound.Value!, Request(context)),
				action.Name,
				Format(id)
			).ConfigureAwait(false);
		}
	}

	private static string Format(TId id) => Convert.ToString(id, System.Globalization.CultureInfo.InvariantCulture) ?? "";

	// after a write that succeeded: told to whoever watches this module's changes
	private static async ValueTask Publish(HttpContext context, ChangeKind kind, string? id, T? item, string? action = null)
	{
		// first, so the next read is not answered from what this write changed
		await ServerCache.Evict(context, typeof(T).FullName ?? typeof(T).Name, id).ConfigureAwait(false);
		context.RequestServices.GetService<ChangeFeeds>()?.Publish(new Change<T>(
			kind,
			id,
			item,
			action,
			context.User,
			(context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow()
		)
		{ Tenant = Tenancy.Of(context) });
	}

	private static async Task Complete(
		HttpContext context,
		IRepresentation representation,
		string location,
		Func<ValueTask<object?>> call,
		string action,
		string? id
	)
	{
		var result = await Guard<T>(context, representation, null, new FormTarget(location, location, false), call).ConfigureAwait(false);
		if (result is not { } outcome)
			return;
		if (outcome.Value is null or false)
		{
			await NotFound(context, representation).ConfigureAwait(false);
			return;
		}
		// the action started a job: 202, and where to follow it
		if (outcome.Value is JobStarted started)
		{
			await representation.WriteAsync(
				context,
				new Reply<T>.Accepted(started.Id, AsyncOperations.StatusLocation(context, started), location, started.Preferred)
			).ConfigureAwait(false);
			return;
		}
		var value = outcome.Value is true ? null : outcome.Value;
		await Publish(context, ChangeKind.Acted, id, value as T, action).ConfigureAwait(false);
		await representation.WriteAsync(context, new Reply<T>.Changed(value, location, outcome.Notices)).ConfigureAwait(false);
	}

	// ---- streams

	private void MapDownload(DownloadOperation<T, TId, TService> download)
	{
		if (Replaced(download) || download.Call is not { } call)
			return;
		_ = Add(download, HttpMethods.Get, _key.ItemTemplate + "/" + download.Name, async context =>
		{
			if (
				!_key.TryRead(context, out var id) ||
				((download.Allows is not null || download.Policy is not null) && !await AllowedNow(context, download, id).ConfigureAwait(false)) ||
				await call(Service(context), id, Request(context)).ConfigureAwait(false) is not { } file
			)
			{
				if (!context.Response.HasStarted && context.Response.StatusCode == StatusCodes.Status200OK)
					await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status404NotFound, "Not found.")).ConfigureAwait(false);
				return;
			}
			Cached(context, download);
			await Streams.Send(context, file).ConfigureAwait(false);
		}).WithMetadata(new ExcludeFromDescriptionAttribute());
	}

	// for a file there is no page to say it on: the status does
	private async Task<bool> AllowedNow(HttpContext context, Operation operation, TId id)
	{
		var request = Request(context);
		if (await _f.Show.Call!(Service(context), id, request).ConfigureAwait(false) is not { } current)
			// with a policy, an item there is nothing to ask it about is not let through
			return operation.Policy is null;
		if (operation.Policy is { } policy && !await Authorized(context, policy, current).ConfigureAwait(false))
			return false;
		if (operation.Allows is not { } allows || allows(current, request))
			return true;
		await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status409Conflict, "That is not possible now.")).ConfigureAwait(false);
		return false;
	}

	private void MapSeed()
	{
		if (_f.SeedMake is not { } make || _f.Create.Call is not { } create)
			return;
		var count = _f.SeedCount;
		services
			.GetRequiredService<SeedSources>()
			.Sources
			.Enqueue((module.GetType().Name, (provider, cancellation) => Seeding.Run(provider, count, make, create, cancellation)));
	}

	// the module's pages for the sitemap: it lists the module and each item, under whatever prefix MapModules() was given
	private void MapSitemap()
	{
		if (!_f.Sitemap.HasCall)
			return;
		if (_key.Parents || module.Pattern.Contains('{', StringComparison.Ordinal))
			throw new InvalidOperationException(
				$"{module.GetType().Name} declares Sitemap, which a module under a parent cannot: its route has parameters of its own."
			);
		var call = _f.Sitemap.Call!;
		var modified = _f.Sitemap.Modified;
		var listed = _f.List.HasCall || _f.List.Replacement is not null;
		var shown = _f.Show.Call is not null || _f.Show.Replacement is not null;
		services.GetRequiredService<SitemapSources>().Sources.Enqueue(Urls);

		async IAsyncEnumerable<SitemapUrl> Urls(HttpContext context)
		{
			var path = _paths[module.GetType()];
			if (listed)
				yield return new SitemapUrl(path, null);
			if (!shown)
				yield break;
			await foreach (var item in call(Service(context), context.RequestAborted).WithCancellation(context.RequestAborted).ConfigureAwait(false))
				yield return new SitemapUrl(path + _key.Item(shape.Id(item)), modified?.Invoke(item));
		}
	}

	private void MapImport()
	{
		var import = _f.Import;
		if (Replaced(import) || !import.HasCall)
			return;
		if (_f.Create.Call is not { } create)
			throw new InvalidOperationException($"{module.GetType().Name} declares Import, which makes each row with Create: give it a Create.");
		if (_key.Parents)
			throw new InvalidOperationException(
				$"{module.GetType().Name} declares Import, which a module under a parent cannot: its rows would have no parent."
			);
		_ = Add(import, HttpMethods.Post, "/import", async context =>
		{
			try
			{
				await Import(context, import, create).ConfigureAwait(false);
			}
			catch (BadHttpRequestException e) when (!context.Response.HasStarted)
			{
				await Problems.WriteAsync(
					context,
					Problems.Of(e.StatusCode, e.StatusCode == StatusCodes.Status413PayloadTooLarge ? "That is too large." : "The request could not be read.")
				).ConfigureAwait(false);
			}
		}).WithMetadata(new ExcludeFromDescriptionAttribute());
	}

	private async Task Import(HttpContext context, ImportOperation<T, TService> import, Func<TService, T, RequestContext, ValueTask<object?>> create)
	{
		IRepresentation? page = null;
		var type = MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var parsed) ? parsed.MediaType.Value : null;
		var form = string.Equals(type, "multipart/form-data", StringComparison.OrdinalIgnoreCase);
		var csv = string.Equals(type, "text/csv", StringComparison.OrdinalIgnoreCase);
		if (
			!form && !csv && !string.Equals(type, "application/x-ndjson", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(type, "application/jsonl", StringComparison.OrdinalIgnoreCase)
		)
		{
			await Problems.WriteAsync(
				context,
				Problems.Of(StatusCodes.Status415UnsupportedMediaType, "Unsupported media type.", "Send text/csv or application/x-ndjson.")
			).ConfigureAwait(false);
			return;
		}
		Streams.Limit(context, import.MaxBodyBytes);
		using var buffer = new MemoryStream();
		if (form)
		{
			// a browser's form: answered as a page is, and its token is the one of any other form
			context.Response.Headers.Append("Vary", "Accept");
			if (Negotiation.Pick(context.Request, representations) is not { } picked)
			{
				await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status406NotAcceptable, "Not acceptable.")).ConfigureAwait(false);
				return;
			}
			page = picked;
			if (await Receive(context, page).ConfigureAwait(false) is not { } upload)
				return;
			var found = false;
			await foreach (var file in upload.Files(context.RequestAborted).ConfigureAwait(false))
			{
				csv =
					!(file.FileName.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase) || file.FileName.EndsWith(
						".jsonl",
						StringComparison.OrdinalIgnoreCase
					) || file.ContentType.Contains("ndjson", StringComparison.OrdinalIgnoreCase) || file.ContentType.Contains(
						"jsonl",
						StringComparison.OrdinalIgnoreCase
					));
				await file.Content.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
				found = true;
				break;
			}
			if (!found)
			{
				await Refuse(context, page, Problems.BadRequest("Choose a file to import.", null)).ConfigureAwait(false);
				return;
			}
		}
		else
			await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
		string text;
		try
		{
			text = new System.Text.UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
		}
		catch (System.Text.DecoderFallbackException)
		{
			await Refuse(context, page, Problems.BadRequest("The file is not UTF-8 text.", null)).ConfigureAwait(false);
			return;
		}
#pragma warning disable CA2263
		var info = (JsonTypeInfo<T>)context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions.GetTypeInfo(typeof(T));
#pragma warning restore CA2263
		string? unknown = null;
		var rows = csv ? ImportReader.Csv(text, info, out unknown) : ImportReader.Ndjson(text, info);
		if (rows is null)
		{
			await Refuse(context, page, Problems.BadRequest($"The column '{unknown}' is not a member of {typeof(T).Name}.", null)).ConfigureAwait(false);
			return;
		}
		if (rows.Count == 0 || rows.Count > import.MaxRowCount)
		{
			await Refuse(
				context,
				page,
				Problems.BadRequest(rows.Count == 0 ? "There are no rows." : $"At most {import.MaxRowCount} rows are imported at once.", null)
			).ConfigureAwait(false);
			return;
		}

		var set = context.RequestServices.GetService<ConstraintSet<T>>();
		foreach (var row in rows.Where(r => r.Item is not null))
		{
			if (set is null)
				continue;
			foreach (var (key, messages) in JsonRepresentation.Keys(context, set.Validate(row.Item!, TimeProviderOf(context))))
				row.Errors[key] = [.. messages];
		}
		var invalid = rows.Where(r => r.Errors.Count > 0).ToList();
		if (invalid.Count > 0 && !import.Partial)
		{
			var errors = new Dictionary<string, string[]>();
			foreach (var row in invalid)
			{
				foreach (var (member, messages) in row.Errors)
					errors[$"rows[{row.Number}]{(member.Length > 0 ? "." + member : "")}"] = [.. messages];
			}
			await Refuse(
				context,
				page,
				new HttpValidationProblemDetails(errors)
				{
					Status = StatusCodes.Status400BadRequest,
					Title = $"Nothing was imported: {invalid.Count} of {rows.Count} rows are not valid."
				}
			).ConfigureAwait(false);
			return;
		}

		var created = 0;
		foreach (var row in rows.Where(r => r.Errors.Count == 0))
		{
			var (made, failed) = await Made(context, create, row.Item!).ConfigureAwait(false);
			if (made is { } item)
			{
				created++;
				await Publish(context, ChangeKind.Created, Format(shape.Id(item)), item).ConfigureAwait(false);
				continue;
			}
			foreach (var (key, messages) in failed)
				row.Errors[key] = messages;
			if (!import.Partial)
			{
				await Refuse(
					context,
					page,
					Problems.Of(
						StatusCodes.Status409Conflict,
						$"Row {row.Number} could not be made, and {created} before it were.",
						"There is no transaction: what was made stays made."
					)
				).ConfigureAwait(false);
				return;
			}
		}

		var rejected = new JsonArray();
		foreach (var row in rows.Where(r => r.Errors.Count > 0))
		{
			var errors = new JsonObject();
			foreach (var (member, messages) in row.Errors)
				errors[member] = new JsonArray([.. messages.Select(m => (JsonNode?)JsonValue.Create(m))]);
			rejected.Add((JsonNode?)new JsonObject { ["row"] = row.Number, ["errors"] = errors });
		}
		if (page is not null)
		{
			List<Violation> notices = [new Violation($"Imported {created} of {rows.Count} rows.") { Severity = Severity.Warning }];
			foreach (var row in rows.Where(r => r.Errors.Count > 0).Take(4))
			{
				var why = string.Join(" ", row.Errors.SelectMany(e => e.Value.Select(v => e.Key.Length > 0 ? $"{e.Key}: {v}" : v)));
				notices.Add(new Violation($"Row {row.Number}: {why}") { Severity = Severity.Warning });
			}
			await page.WriteAsync(context, new Reply<T>.Changed(null, ModulePath(context), notices)).ConfigureAwait(false);
			return;
		}
		context.Response.StatusCode = rejected.Count > 0 ? StatusCodes.Status207MultiStatus : StatusCodes.Status200OK;
		context.Response.ContentType = "application/json";
		await context
			.Response
			.WriteAsync(new JsonObject { ["created"] = created, ["rejected"] = rejected }.ToJsonString(), System.Text.Encoding.UTF8, context.RequestAborted)
			.ConfigureAwait(false);
	}

	private static Task Refuse(HttpContext context, IRepresentation? page, ProblemDetails problem) =>
		page is null ? Problems.WriteAsync(context, problem) : page.WriteAsync(context, new Reply<T>.Failed(problem));

	// one row through Create: what it made, or why it was refused
	private static async Task<(T? Created, Dictionary<string, List<string>> Errors)> Made(
		HttpContext context,
		Func<TService, T, RequestContext, ValueTask<object?>> create,
		T item
	)
	{
		IReadOnlyList<Violation> violations;
		try
		{
			switch (await create(Service(context), item, Request(context)).ConfigureAwait(false))
			{
				case Result<T>.Ok ok:
					return (ok.Value, []);
				case Result<T>.Fail fail:
					violations = fail.Violations;
					break;
				case T made:
					return (made, []);
				default:
					return (null, new Dictionary<string, List<string>> { [""] = ["The row was not made."] });
			}
		}
		catch (ConstraintViolationException e)
		{
			violations = e.Violations;
		}
		var errors = JsonRepresentation.Keys(context, violations).ToDictionary(k => k.Key, k => k.Value.ToList());
		return (null, errors.Count > 0 ? errors : new Dictionary<string, List<string>> { [""] = ["The row was not made."] });
	}

	private void MapEvents()
	{
		var events = _f.Events;
		if (Replaced(events) || events.Call is not { } call)
			return;
		_ = Add(events, HttpMethods.Get, "/events", async context =>
		{
			var data = events.Html is { } html ? item => Streams.Render(html(item)) : Json(context);
			var items = call(Service(context), Request(context));
			await Streams.Events(context, items, data, events.EventId, events.EventName, events.RetryAfter, events.HeartbeatEvery).ConfigureAwait(false);
		}).WithMetadata(new ExcludeFromDescriptionAttribute());
	}

	private static Func<T, string> Json(HttpContext context)
	{
		var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
		// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
		var info = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
#pragma warning restore CA2263
		return item => JsonSerializer.Serialize(item, info);
	}

	private void MapUpload(UploadAction<T, TId, TService> upload)
	{
		var call = upload.Call ??
			throw new InvalidOperationException($"{module.GetType().Name}: the upload '{upload.Name}' has no call. Give it one with UseAsync.");

		async Task Receiving(HttpContext context)
		{
			context.Response.Headers.Append("Vary", "Accept");
			if (Negotiation.Pick(context.Request, representations) is not { } representation)
			{
				await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status406NotAcceptable, "Not acceptable.")).ConfigureAwait(false);
				return;
			}
			try
			{
				if (!_key.TryRead(context, out var id))
				{
					await NotFound(context, representation).ConfigureAwait(false);
					return;
				}
				if (!await PermittedFor(context, representation, upload, id).ConfigureAwait(false))
					return;
				Streams.Limit(context, upload.Limit);
				if (await Receive(context, representation).ConfigureAwait(false) is not { } body)
					return;
				await Complete(
					context,
					representation,
					Existing(context, id).Action,
					() => call(Service(context), id, body, Request(context)),
					upload.Name,
					Format(id)
				).ConfigureAwait(false);
			}
			catch (BadHttpRequestException e) when (!context.Response.HasStarted)
			{
				var problem = Problems.Of(e.StatusCode, e.StatusCode == StatusCodes.Status413PayloadTooLarge ? "That is too large." : e.Message);
				await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
			}
		}

		Described(
			upload,
			"POST",
			_key.ItemTemplate + "/" + upload.Name,
			Receiving,
			id: true,
			accepts: null,
			answer: AnswerOf(upload.Returns),
			errors: [StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status413PayloadTooLarge]
		);
	}

	// The body, once its sender is known to be allowed to send it. The usual antiforgery check reads a whole form to find the
	// token, so here it has to come in a header, or be the first part of the upload.
	private async Task<Upload?> Receive(HttpContext context, IRepresentation representation)
	{
		var request = context.Request;
		MultipartReader? multipart = null;
		MultipartSection? first = null;
		if (
			MediaTypeHeaderValue.TryParse(request.ContentType, out var type) && type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
		)
		{
			var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).ToString();
			if (boundary.Length is 0 or > 200)
				throw new BadHttpRequestException("The multipart boundary is missing or too long.");
			multipart = new MultipartReader(boundary, request.Body);
			first = await multipart.ReadNextSectionAsync(context.RequestAborted).ConfigureAwait(false);
		}

		// only what a form on another site could send needs the token; anything else is preflighted
		var fromAForm = multipart is not null || request.HasFormContentType || string.IsNullOrEmpty(request.ContentType) ||
			(type?.MediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase) ?? false);
		if (_forms.Length == 0 || !fromAForm)
			return new Upload(request, multipart, first);

		var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
		var options = context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
		if (
			options.HeaderName is { } header && request.Headers[header].Count == 0 && first is not null && ContentDispositionHeaderValue.TryParse(
				first.ContentDisposition,
				out var disposition
			) && !disposition.FileName.HasValue && HeaderUtilities.RemoveQuotes(disposition.Name).Equals(options.FormFieldName, StringComparison.Ordinal)
		)
		{
			using var reader = new StreamReader(first.Body);
			var token = new char[4096];
			var length = await reader.ReadBlockAsync(token, context.RequestAborted).ConfigureAwait(false);
			request.Headers[header] = new string(token, 0, length);
			first = await multipart!.ReadNextSectionAsync(context.RequestAborted).ConfigureAwait(false);
		}

		// without the header the check would go and read the form itself
		if (options.HeaderName is { } name && request.Headers[name].Count > 0 && await antiforgery.IsRequestValidAsync(context).ConfigureAwait(false))
			return new Upload(request, multipart, first);

		var problem = Problems.BadRequest("That form was invalid or has expired.", "The token goes in a header, or first in the form.");
		await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
		return null;
	}

	// ---- state and versions

	// who may comes first, so the state of an item is not given away to someone who may not touch it
	private static async Task<bool> Permitted(HttpContext context, IRepresentation representation, Operation operation, T current)
	{
		if (operation.Policy is { } policy && !await Authorized(context, policy, current).ConfigureAwait(false))
			return false;
		if (operation.Allows is not { } allows || allows(current, Request(context)))
			return true;
		var problem = Problems.Of(StatusCodes.Status409Conflict, $"That is not possible for this {typeof(T).Name.ToLowerInvariant()} now.");
		await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
		return false;
	}

	// what the authorization middleware does for an endpoint, with the item as the resource: a refusal is answered here
	private static async Task<bool> Authorized(HttpContext context, string name, T item)
	{
		var services = context.RequestServices;
		var policy = await services.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(name).ConfigureAwait(false) ??
			throw new InvalidOperationException($"No authorization policy is called '{name}'.");
		var evaluator = services.GetRequiredService<IPolicyEvaluator>();
		var authentication = await evaluator.AuthenticateAsync(policy, context).ConfigureAwait(false);
		var result = await evaluator.AuthorizeAsync(policy, authentication, context, item).ConfigureAwait(false);
		if (result.Succeeded)
			return true;
		await services.GetRequiredService<IAuthorizationMiddlewareResultHandler>().HandleAsync(Nothing, context, policy, result).ConfigureAwait(false);
		return false;
	}

	private static readonly RequestDelegate Nothing = static _ => Task.CompletedTask;

	// an action has no other reason to load the item
	private async Task<bool> PermittedFor(HttpContext context, IRepresentation representation, Operation action, TId id)
	{
		if (action.Allows is null && action.Policy is null)
			return true;
		if (await _f.Show.Call!(Service(context), id, Request(context)).ConfigureAwait(false) is { } current)
			return await Permitted(context, representation, action, current).ConfigureAwait(false);
		await NotFound(context, representation).ConfigureAwait(false);
		return false;
	}

	/// <summary>Whether the client changed what is there now, and the version it said it was changing.</summary>
	private async Task<(bool Fresh, string? Expected)> Precondition(HttpContext context, IRepresentation representation, T current)
	{
		if (_f.VersionOf is not { } versionOf)
			return (true, null);
		var version = versionOf(current);
		var sent = context.Request.HasFormContentType
			? (await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))[FormVersionField].ToString()
			: context.Request.Headers.IfMatch.ToString();
		if (sent == "*" || sent == version || sent == ETag(version))
			return (true, version);
		var problem = sent.Length == 0
			? Problems.Of(StatusCodes.Status428PreconditionRequired, "Say which version you are changing.", "Send the ETag you were given as If-Match.")
			: Problems.Of(StatusCodes.Status412PreconditionFailed, "This has changed since you read it.", "Read it again, then make your change.");
		await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
		return (false, null);
	}

	private const string FormVersionField = "_version";

	private static string ETag(string version) => $"\"{Uri.EscapeDataString(version)}\"";

	private static void Cached(HttpContext context, Operation operation)
	{
		if (operation.CacheControlValue is { } directives)
			context.Response.Headers.CacheControl = directives;
	}

	/// <summary>Whether the client already has this version: <c>If-None-Match</c> names it, or <c>*</c>. Tags compare weakly, as RFC 9110 has it for this header.</summary>
	private static bool NotModified(HttpContext context)
	{
		if (
			!(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) ||
			context.Response.Headers.ETag.ToString() is not { Length: > 0 } sent
		)
			return false;
		var current = EntityTagHeaderValue.Parse(sent);
		return context
			.Request
			.GetTypedHeaders()
			.IfNoneMatch
			.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(current, useStrongComparison: false));
	}

	private void Tag(HttpContext context, T item)
	{
		if (_f.VersionOf is { } versionOf)
			context.Response.Headers.ETag = ETag(versionOf(item));
	}

	// ---- what every handler goes through

	/// <summary>Negotiates and checks the antiforgery token before anything runs, so a refused request changes nothing.</summary>
	private RequestDelegate Handler(bool formsOnly, Func<HttpContext, IRepresentation, Task> run, bool once = false) =>
		async context =>
		{
			// the whole body is compared with what the key was first sent with, so it is kept from before anything reads it
			if (once && context.Request.Headers.ContainsKey(Idempotency.Header))
				context.Request.EnableBuffering();
			context.Response.Headers.Append("Vary", "Accept");
			var offered = formsOnly ? _forms : representations;
			if (Negotiation.Pick(context.Request, offered) is not { } representation)
			{
				var types = string.Join(" and ", offered.Select(r => $"{r.Type}/{r.Subtype}"));
				await Problems.WriteAsync(
					context,
					Problems.Of(StatusCodes.Status406NotAcceptable, "Not acceptable.", $"This route answers {types}.")
				).ConfigureAwait(false);
				return;
			}

			try
			{
				// a JSON body cannot be sent cross-origin without a preflight; anything else a form could send needs the token
				if (
					_forms.Length > 0 && HttpMethods.IsPost(context.Request.Method) && !context.Request.HasJsonContentType() && !NothingToForge(context) &&
					!await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context).ConfigureAwait(false)
				)
				{
					var problem = Problems.BadRequest("That form was invalid or has expired.", "Reload the page and try again.");
					await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
					return;
				}
				if (once)
					await Idempotency.Run<T>(context, representation, run).ConfigureAwait(false);
				else
					await run(context, representation).ConfigureAwait(false);
			}
			catch (ConstraintViolationException e)
			{
				await representation.WriteAsync(context, new Reply<T>.Rejected(e.Violations, null, null)).ConfigureAwait(false);
			}
			catch (AntiforgeryValidationException e) when (!context.Response.HasStarted)
			{
				// thrown rather than answered when the form cannot even be read, as one past FormOptions' limits cannot
				var title = e.InnerException is InvalidDataException ? "The form is too large." : "That form was invalid or has expired.";
				await representation.WriteAsync(context, new Reply<T>.Failed(Problems.BadRequest(title, null))).ConfigureAwait(false);
			}
			catch (BadHttpRequestException e) when (!context.Response.HasStarted)
			{
				var problem = Problems.Of(e.StatusCode, "The request could not be read.");
				await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
			}
		};

	// A POST with no body and no content type, which no form sends, needs no token when no page elsewhere can have sent it: the
	// browser says it is this app's own page (Sec-Fetch-Site, which a page cannot set), or it names no page at all, so none did.
	private static bool NothingToForge(HttpContext context)
	{
		var request = context.Request;
		if (!string.IsNullOrEmpty(request.ContentType))
			return false;
		if (request.ContentLength != 0 && context.Features.Get<IHttpRequestBodyDetectionFeature>() is not { CanHaveBody: false })
			return false;
		var site = request.Headers["Sec-Fetch-Site"];
		return site == "same-origin" || (site.Count == 0 && request.Headers.Origin.Count == 0);
	}

	private async Task<Bound<TValue>?> Read<TValue>(HttpContext context, IRepresentation representation, TValue? current) where TValue : class
	{
		if (representations.FirstOrDefault(r => r.CanRead(context.Request)) is not { } reader)
		{
			var problem = Problems.Of(StatusCodes.Status415UnsupportedMediaType, "Unsupported media type.");
			await representation.WriteAsync(context, new Reply<TValue>.Failed(problem)).ConfigureAwait(false);
			return null;
		}
		var bound = await reader.ReadAsync(context, current).ConfigureAwait(false);
		if (bound.Problem is null && bound.Value is not null)
			return bound;
		await representation.WriteAsync(context, new Reply<TValue>.Failed(bound.Problem ?? Problems.BadRequest("The body is empty.", null))).ConfigureAwait(
			false
		);
		return null;
	}

	// a row was added or removed: the form again, with what could not be parsed and nothing checked or saved
	private static async Task<bool> Redisplayed<TValue>(
		HttpContext context,
		IRepresentation representation,
		Bound<TValue> bound,
		TValue value,
		FormTarget target
	) where TValue : class
	{
		if (!bound.Redisplay)
			return false;
		Reply<TValue> reply = bound.Violations.Count == 0
			? new Reply<TValue>.Editing(value, target)
			: new Reply<TValue>.Rejected(bound.Violations, value, target);
		await representation.WriteAsync(context, reply).ConfigureAwait(false);
		return true;
	}

	private static IReadOnlyList<Violation> Check<TValue>(
		HttpContext context,
		Bound<TValue> bound,
		Func<ConstraintSet<TValue>, IReadOnlyList<Violation>> check
	) where TValue : class => context.RequestServices.GetService<ConstraintSet<TValue>>() is { } set ? [.. bound.Violations, .. check(set)] : bound.Violations;

	private static TimeProvider? TimeProviderOf(HttpContext context) => context.RequestServices.GetService<TimeProvider>();

	private static async Task<bool> Rejected<TValue>(
		HttpContext context,
		IRepresentation representation,
		IReadOnlyList<Violation> violations,
		TValue? attempted,
		FormTarget target
	) where TValue : class
	{
		if (!violations.Any(v => v.Severity == Severity.Error))
			return false;
		await representation.WriteAsync(context, new Reply<TValue>.Rejected(violations, attempted, target)).ConfigureAwait(false);
		return true;
	}

	private readonly record struct Outcome(object? Value, IReadOnlyList<Violation> Notices);

	// runs the service call; a refusal (thrown, or a failed Result) is answered here and returns null
	private static async Task<Outcome?> Guard<TValue>(
		HttpContext context,
		IRepresentation representation,
		TValue? attempted,
		FormTarget target,
		Func<ValueTask<object?>> call
	) where TValue : class
	{
		IReadOnlyList<Violation> violations;
		try
		{
			switch (await call().ConfigureAwait(false))
			{
				case Result<T>.Ok ok:
					return new Outcome(ok.Value, []);
				case Result<T>.Fail fail:
					violations = fail.Violations;
					break;
				case ApplyOutcome<T>.Applied applied:
					return new Outcome(applied.Value, applied.Notices);
				case ApplyOutcome<T>.Noop noop:
					return new Outcome(noop.Value, []);
				case ApplyOutcome<T>.Failure failure:
					violations = failure.Violations;
					break;
				case var value:
					return new Outcome(value, []);
			}
		}
		catch (ConstraintViolationException e)
		{
			violations = e.Violations;
		}
		await representation.WriteAsync(context, new Reply<TValue>.Rejected(violations, attempted, target)).ConfigureAwait(false);
		return null;
	}

	private static Task NotFound(HttpContext context, IRepresentation representation) =>
		representation.WriteAsync(context, new Reply<T>.Failed(Problems.Of(StatusCodes.Status404NotFound, $"{typeof(T).Name} not found.")));

	private static TService Service(HttpContext context) => context.RequestServices.GetRequiredService<TService>();

	private string ModulePath(HttpContext context) =>
		context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>()?.Path(context) ?? (context.Request.PathBase + module.Pattern);

	private FormTarget New(HttpContext context) => new(ModulePath(context), ModulePath(context), true);

	private FormTarget Existing(HttpContext context, TId id)
	{
		var item = ModulePath(context) + _key.Item(id);
		return new FormTarget(item, item, false);
	}

	// ---- endpoints

	private bool Once(Operation operation) => operation.Once || _f.Once;

	private bool Replaced(Operation operation)
	{
		if (operation.Replacement is not { } replacement)
			return false;
		replacement(group);
		return true;
	}

	private IEndpointConventionBuilder Add(Operation operation, string method, string template, RequestDelegate handler)
	{
		var called = _key.Parents ? UnderParent(handler) : handler;
		called = Tenanted(called);
		if (operation.Retirement is { } retirement)
			called = Retiring(called, retirement);
		called = Observed(operation, method, template, called);
		if (operation.Stored is not null)
		{
			var inner = called;
			called = context =>
			{
				ServerCache.CheckMiddleware(context);
				return inner(context);
			};
		}
		var endpoint = group.MapMethods(template, [method], called);
		if (operation is ListOperation<T, TService> { FeedOf: { } feed } && method == HttpMethods.Get)
			_ = endpoint.WithMetadata(feed);
		if (operation.Stored is { } lifetime && method == HttpMethods.Get)
			_ = endpoint.WithMetadata(new ModuleCachePolicy(lifetime, typeof(T).FullName ?? typeof(T).Name, ReferenceEquals(operation, _f.Show)));
		// the same answer without the body: for what is read, not for the pages of a form or the stream of events
		if (
			method == HttpMethods.Get &&
			(ReferenceEquals(operation, _f.List) || ReferenceEquals(operation, _f.Show) || operation is DownloadOperation<T, TId, TService>)
		)
		{
			var head = group.MapMethods(template, [HttpMethods.Head], Headless(called)).WithMetadata(new ExcludeFromDescriptionAttribute());
			foreach (var convention in operation.Conventions)
				convention(head);
		}
		var name = operation switch
		{
			_ when ReferenceEquals(operation, _f.Create) => ModuleRequest.Create,
			_ when ReferenceEquals(operation, _f.Update) => ModuleRequest.Update,
			_ when ReferenceEquals(operation, _f.Patch) => ModuleRequest.Patch,
			_ when ReferenceEquals(operation, _f.Delete) => ModuleRequest.Delete,
			ActionOperation<TId, TService> action => action.Name,
			_ => null
		};
		if (name is not null)
			_ = endpoint.WithMetadata(new OperationName(name));
		// what OpenAPI reads as deprecated
		if (operation.Retirement is not null)
			_ = endpoint.WithMetadata(new ObsoleteAttribute());
		foreach (var convention in operation.Conventions)
			convention(endpoint);
		return endpoint;
	}

	// a span, two metrics and the log lines of a refusal, named for the operation and not for its route
	private RequestDelegate Observed(Operation operation, string method, string template, RequestDelegate handler)
	{
		var name = operation switch
		{
			_ when ReferenceEquals(operation, _f.List) => "list",
			_ when ReferenceEquals(operation, _f.Show) => "show",
			_ when ReferenceEquals(operation, _f.Create) => ModuleRequest.Create[1..],
			_ when ReferenceEquals(operation, _f.Update) => ModuleRequest.Update[1..],
			_ when ReferenceEquals(operation, _f.Delete) => ModuleRequest.Delete[1..],
			_ when ReferenceEquals(operation, _f.Events) => "events",
			ActionOperation<TId, TService> action => action.Name,
			DownloadOperation<T, TId, TService> download => download.Name,
			_ => "other"
		};
		// the page that asks for what a write would take, and the route that asks whether it would be accepted
		if (template.EndsWith(Validate, StringComparison.Ordinal))
			name += ".validate";
		else if (method == HttpMethods.Get && name is "create" or "update" or "delete")
			name += ".form";
		var logger = services.GetService<ILoggerFactory>()?.CreateLogger(Telemetry.Name) ?? NullLogger.Instance;
		return Telemetry.Observe(handler, Telemetry.ModuleName(module.GetType()), _tag, name, logger);
	}

	// HEAD runs what GET runs, and the body goes nowhere: a test server, unlike Kestrel, would send it
	private static RequestDelegate Headless(RequestDelegate handler) =>
		context =>
		{
			context.Response.Body = Stream.Null;
			return handler(context);
		};

	private static RequestDelegate Retiring(RequestDelegate handler, Deprecation retirement) =>
		context =>
		{
			retirement.Apply(context.Response);
			return handler(context);
		};

	// a request of an app with tenants that is nobody's is not found: it does not say which tenants there are
	private static RequestDelegate Tenanted(RequestDelegate handler) =>
		context => Tenancy.TryEnter(context) ? handler(context) : Problems.WriteAsync(context, Problems.Of(StatusCodes.Status404NotFound, "Not found."));

	// every route under another record, the item's included, is a 404 when the path's part of the key does not parse
	private RequestDelegate UnderParent(RequestDelegate handler) =>
		context => _key.TryPlace(context, default, out _)
			? handler(context)
			: Problems.WriteAsync(context, Problems.Of(StatusCodes.Status404NotFound, "Not found."));

	// a page only a browser asks for, or the POST alias of PUT and DELETE: not part of the described API
	private void Page(Operation operation, string template, RequestDelegate handler) => Undescribed(Add(operation, HttpMethods.Get, template, handler));

	private void Alias(Operation operation, string template, RequestDelegate handler) => Undescribed(Add(operation, HttpMethods.Post, template, handler));

	// what names the operation's own route would be a duplicate on these
	private static void Undescribed(IEndpointConventionBuilder endpoint)
	{
		_ = endpoint.WithMetadata(new ExcludeFromDescriptionAttribute());
		endpoint.Add(static builder =>
		{
			foreach (var name in builder.Metadata.Where(m => m is IEndpointNameMetadata or IRouteNameMetadata).ToArray())
				_ = builder.Metadata.Remove(name);
		});
	}

	/// <summary>What a success looks like: <paramref name="Noticed"/> when warnings can wrap the value.</summary>
	private readonly record struct Answer(int Status, Type? Type, bool Noticed = false);

	private IReadOnlyList<int> Preconditions =>
		_f.VersionOf is null ? [] : [StatusCodes.Status412PreconditionFailed, StatusCodes.Status428PreconditionRequired];

	// what the call's return type says will be answered, matching what Guard and Complete do with it
	private Answer AnswerOf(Type returns)
	{
		if (returns == typeof(void) || returns == typeof(bool) || returns == typeof(bool?))
			return new(StatusCodes.Status204NoContent, null);
		if (typeof(Result<T>).IsAssignableFrom(returns))
			return new(StatusCodes.Status200OK, typeof(T));
		if (typeof(ApplyOutcome<T>).IsAssignableFrom(returns))
			return new(StatusCodes.Status200OK, typeof(T), Noticed: true);
		var type = Nullable.GetUnderlyingType(returns) ?? returns;
		// a type the app's JSON context does not know would fail the whole document
		var options = services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
		var known = type != typeof(object) && options.TypeInfoResolver?.GetTypeInfo(type, options) is not null;
		return new(StatusCodes.Status200OK, known ? type : null);
	}

	// a RequestDelegate endpoint carries no description of itself, so ApiExplorer (and OpenAPI) is told by hand
	private void Described(
		Operation operation,
		string method,
		string template,
		RequestDelegate handler,
		bool id,
		ParameterInfo? accepts,
		Answer answer,
		IReadOnlyList<int> errors,
		IReadOnlyList<QueryParameter>? query = null
	)
	{
		var endpoint = Add(operation, method, template, handler);
		if (!_describe)
			return;
		var metadata = new List<object> { handler.Method, new TagsAttribute(_tag) };
		if (answer is { Noticed: true, Type: not null })
		{
			_described.Noticed<T>();
			// first: net10.0 keeps only the last shape of a status, and the value itself is the usual one
			metadata.Add(new ResponseDescription(typeof(Noticed<T>), answer.Status));
		}
		metadata.Add(new ResponseDescription(answer.Type, answer.Status));
		// a composite key is described by its route parameters alone
		if (id && _key.IsId)
			metadata.Add(new IdDescription(IdParameter()));
		foreach (var parameter in query ?? [])
			metadata.Add(new QueryDescription(parameter));
		if (accepts is not null)
			metadata.Add(new BodyDescription(accepts));

		var name = _paths.OperationName(OperationId(operation));
		// added after the operation's own conventions, so what they declare wins
		endpoint.Add(builder =>
		{
			var declared = builder.Metadata.OfType<IProducesResponseTypeMetadata>().Select(r => r.StatusCode).ToHashSet();
			foreach (var item in metadata)
				builder.Metadata.Add(item);
			foreach (var status in errors.Where(s => !declared.Contains(s)).Order())
			{
				var problem = status == StatusCodes.Status400BadRequest ? typeof(HttpValidationProblemDetails) : typeof(ProblemDetails);
				builder.Metadata.Add(new ResponseDescription(problem, status, "application/problem+json"));
			}
			if (!builder.Metadata.OfType<IEndpointNameMetadata>().Any())
				builder.Metadata.Add(new EndpointNameMetadata(name));
		});
	}

	// Notes.List, Notes.Get, Notes.Archive: the module and what it does, which a generator can group by and an app's own
	// endpoint names are unlikely to be
	private string OperationId(Operation operation)
	{
		var type = module.GetType().Name.Split('`')[0];
		var name = type.EndsWith("Module", StringComparison.Ordinal) && type.Length > "Module".Length ? type[..^"Module".Length] : type;
		var action = operation switch
		{
			_ when ReferenceEquals(operation, _f.List) => "List",
			_ when ReferenceEquals(operation, _f.Show) => "Get",
			_ when ReferenceEquals(operation, _f.Create) => "Create",
			_ when ReferenceEquals(operation, _f.Update) => "Update",
			_ when ReferenceEquals(operation, _f.Patch) => "Patch",
			_ when ReferenceEquals(operation, _f.Delete) => "Delete",
			ActionOperation<TId, TService> named => Pascal(named.Name),
			_ => throw new InvalidOperationException($"No operation id for {operation.GetType().Name}.")
		};
		return $"{name}.{action}";
	}

	private static string Pascal(string name) =>
		string.Concat(name.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(word => char.ToUpperInvariant(word[0]) + word[1..]));

	private static ParameterInfo IdParameter() => ((Action<TId>)IdShape).Method.GetParameters()[0];

	private static void IdShape(TId id)
	{ }
}
