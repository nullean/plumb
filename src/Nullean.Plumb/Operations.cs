using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>The part every operation shares: add to its endpoint, or replace it altogether.</summary>
public abstract class Operation
{
	internal Action<IEndpointRouteBuilder>? Replacement;
	internal List<Action<IEndpointConventionBuilder>> Conventions { get; } = [];
	// the authorization policy the loaded item has to satisfy
	internal string? Policy;
	// what When said, and what a state machine says: both have to agree
	internal Func<object, RequestContext, bool>? Condition;
	internal Func<object, bool>? Permits;
	internal bool Once;
	internal Deprecation? Retirement;
	// the Cache-Control of a success
	internal string? CacheControlValue;
	// how long the server keeps an answer
	internal TimeSpan? Stored;

	internal Func<object, RequestContext, bool>? Allows
	{
		get
		{
			if (Permits is not { } permits)
				return Condition;
			var condition = Condition;
			return (item, request) => permits(item) && (condition is null || condition(item, request));
		}
	}
	internal abstract bool HasCall { get; }

	internal static string Directives(string value)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(value);
		return value.Any(char.IsControl) ? throw new ArgumentException("A header value is one line.", nameof(value)) : value;
	}

	/// <summary>Adds conventions (authorization, filters, rate limits) to the endpoints this operation maps.</summary>
	public Operation Endpoint(Action<IEndpointConventionBuilder> configure)
	{
		Conventions.Add(configure);
		return this;
	}

	/// <summary>
	/// Announces that this operation goes away on <paramref name="sunset"/>. Every response carries a <c>Deprecation</c> header
	/// (<see href="https://www.rfc-editor.org/rfc/rfc9745">RFC 9745</see>: the date it was deprecated, <paramref name="since"/>, or when this
	/// is called) and a <c>Sunset</c> header (<see href="https://www.rfc-editor.org/rfc/rfc8594">RFC 8594</see>), and, on net11.0, the OpenAPI document marks
	/// the operation <c>deprecated</c> (net10.0's generator ignores it). The operation keeps answering after the date: retiring it is yours. A
	/// <paramref name="documentation"/> link is sent as <c>Link: &lt;...&gt;; rel="deprecation"</c>. Not applied to an operation given to <see cref="Replace"/>.
	/// </summary>
	public Operation Deprecated(DateTimeOffset sunset, DateTimeOffset? since = null, Uri? documentation = null)
	{
		Retirement = new Deprecation(since ?? DateTimeOffset.UtcNow, sunset, documentation);
		return this;
	}

	/// <summary>Maps your own handler instead: nothing conventional is mapped for this operation, so validation and antiforgery are yours too.</summary>
	public void Replace(Action<IEndpointRouteBuilder> map) => Replacement = map;
}

// what a list call is given once the query is read, and what it returns
internal delegate (object? Query, IReadOnlyList<Violation> Violations) ReadQuery(HttpContext context);

public sealed partial class ListOperation<T, TService> : Operation where T : class where TService : class
{
	internal Func<TService, object?, RequestContext, ValueTask<Paged<T>>>? Call;
	internal Func<TService, object?, RequestContext, IAsyncEnumerable<T>>? Stream;
	internal ReadQuery? Reader;
	internal Func<IServiceProvider, IReadOnlyList<QueryParameter>>? Parameters;
	internal bool IsPaged;
	internal int? MaxLimit;
	internal override bool HasCall => Call is not null || Stream is not null;

	/// <summary>
	/// Keeps the answer on the server for <paramref name="lifetime"/>, with ASP.NET Core's output cache (call <c>app.UseOutputCache()</c> after
	/// <c>UseAuthorization()</c>). A create, update, patch, delete or action of this module evicts what it made stale, so the lifetime is
	/// only a limit. Only a JSON answer to a request with no user's identity (no <c>Authorization</c> header, no cookie) is kept, and one
	/// is kept for each <c>Accept</c> and query it was asked with.
	/// </summary>
	public ListOperation<T, TService> Cache(TimeSpan lifetime)
	{
		Stored = lifetime;
		return this;
	}

	/// <summary>
	/// The <c>Cache-Control</c> of a success of this operation, and of nothing else: an error answers none. Plumb never sets one itself, and does
	/// not know whether the answer is for one user: when it is, say <c>private</c> and add a <c>Vary</c> for what tells users apart (<c>Cookie</c>, <c>Authorization</c>).
	/// </summary>
	public ListOperation<T, TService> CacheControl(string directives)
	{
		CacheControlValue = Directives(directives);
		return this;
	}

	/// <summary>
	/// The most a client may ask for with <c>?limit=</c>. A larger number, or one under 1, is a 400 that names the maximum; Plumb does not rewrite
	/// the query record, so the service reads the limit from it (an <c>int?</c> property named <c>Limit</c>) and applies its own default.
	/// </summary>
	public ListOperation<T, TService> Limit(int max)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		MaxLimit = max;
		return this;
	}

	/// <summary>
	/// The query string as a record: <c>?q=x&amp;page=2</c> fills its properties and its constraints are checked before the call. The record needs a
	/// parameterless constructor, as a form's does.
	/// </summary>
	public ListQueryOperation<T, TQuery, TService> Query<TQuery>() where TQuery : class
	{
		Reader = context =>
		{
			var reader = new QueryReader(context.Request.Query);
			var query = context.RequestServices.GetRequiredService<QueryBinder<TQuery>>().Bind(reader);
			var rules = context.RequestServices.GetService<ConstraintSet<TQuery>>();
			var violations = Checked(rules, query, reader, context.RequestServices.GetService<TimeProvider>());
			return (query, MaxLimit is { } max && reader.Limit(max) is { } refused ? [.. violations, refused] : violations);
		};
		Parameters = static services => services.GetRequiredService<QueryBinder<TQuery>>().Parameters;
		return new ListQueryOperation<T, TQuery, TService>(this);
	}

	private static IReadOnlyList<Violation> Checked<TQuery>(
		ConstraintSet<TQuery>? rules,
		TQuery query,
		QueryReader reader,
		TimeProvider? time
	) where TQuery : class => rules is null ? reader.Errors : [.. reader.Errors, .. rules.Validate(query, time)];
	public ListOperation<T, TService> Use(Func<TService, IReadOnlyList<T>> call) => All((s, _, _) => new(call(s)));

	public ListOperation<T, TService> Use(Func<TService, RequestContext, IReadOnlyList<T>> call) => All((s, _, request) => new(call(s, request)));

	public ListOperation<T, TService> UseAsync(Func<TService, CancellationToken, ValueTask<IReadOnlyList<T>>> call) =>
		All((s, _, request) => call(s, request.Cancellation));

	public ListOperation<T, TService> UseAsync(Func<TService, RequestContext, CancellationToken, ValueTask<IReadOnlyList<T>>> call) =>
		All((s, _, request) => call(s, request, request.Cancellation));

	/// <summary>A page at a time: the client asks for the next one with <c>?cursor=</c> and what <see cref="Paged{T}.Next"/> was.</summary>
	public ListOperation<T, TService> UsePaged(Func<TService, RequestContext, Paged<T>> call) => Pages((s, _, request) => new(call(s, request)));

	public ListOperation<T, TService> UsePagedAsync(Func<TService, RequestContext, CancellationToken, ValueTask<Paged<T>>> call) =>
		Pages((s, _, request) => call(s, request, request.Cancellation));

	/// <summary>Items are written to a JSON client as they arrive. A page needs them all, so HTML waits for the last one.</summary>
	public ListOperation<T, TService> UseStream(Func<TService, CancellationToken, IAsyncEnumerable<T>> call) =>
		Streams((s, _, request) => call(s, request.Cancellation));

	public ListOperation<T, TService> UseStream(Func<TService, RequestContext, CancellationToken, IAsyncEnumerable<T>> call) =>
		Streams((s, _, request) => call(s, request, request.Cancellation));

	internal ListOperation<T, TService> All(Func<TService, object?, RequestContext, ValueTask<IReadOnlyList<T>>> call)
	{
		(Call, Stream, IsPaged) = (async (s, q, request) => new Paged<T>(await call(s, q, request).ConfigureAwait(false)), null, false);
		return this;
	}

	internal ListOperation<T, TService> Pages(Func<TService, object?, RequestContext, ValueTask<Paged<T>>> call)
	{
		(Call, Stream, IsPaged) = (call, null, true);
		return this;
	}

	internal ListOperation<T, TService> Streams(Func<TService, object?, RequestContext, IAsyncEnumerable<T>> call)
	{
		(Call, Stream, IsPaged) = (null, call, false);
		return this;
	}
}

/// <summary>A list that reads a <typeparamref name="TQuery"/> from the query string.</summary>
public sealed partial class ListQueryOperation<T, TQuery, TService> where T : class where TQuery : class where TService : class
{
	private readonly ListOperation<T, TService> _list;

	internal ListQueryOperation(ListOperation<T, TService> list) => _list = list;

	public ListOperation<T, TService> Use(Func<TService, TQuery, IReadOnlyList<T>> call) => _list.All((s, q, _) => new(call(s, (TQuery)q!)));

	public ListOperation<T, TService> Use(Func<TService, TQuery, RequestContext, IReadOnlyList<T>> call) =>
		_list.All((s, q, request) => new(call(s, (TQuery)q!, request)));

	public ListOperation<T, TService> UseAsync(Func<TService, TQuery, CancellationToken, ValueTask<IReadOnlyList<T>>> call) =>
		_list.All((s, q, request) => call(s, (TQuery)q!, request.Cancellation));

	public ListOperation<T, TService> UseAsync(Func<TService, TQuery, RequestContext, CancellationToken, ValueTask<IReadOnlyList<T>>> call) =>
		_list.All((s, q, request) => call(s, (TQuery)q!, request, request.Cancellation));

	public ListOperation<T, TService> UsePaged(Func<TService, TQuery, Paged<T>> call) => _list.Pages((s, q, _) => new(call(s, (TQuery)q!)));

	public ListOperation<T, TService> UsePaged(Func<TService, TQuery, RequestContext, Paged<T>> call) =>
		_list.Pages((s, q, request) => new(call(s, (TQuery)q!, request)));

	public ListOperation<T, TService> UsePagedAsync(Func<TService, TQuery, CancellationToken, ValueTask<Paged<T>>> call) =>
		_list.Pages((s, q, request) => call(s, (TQuery)q!, request.Cancellation));

	public ListOperation<T, TService> UsePagedAsync(Func<TService, TQuery, RequestContext, CancellationToken, ValueTask<Paged<T>>> call) =>
		_list.Pages((s, q, request) => call(s, (TQuery)q!, request, request.Cancellation));

	public ListOperation<T, TService> UseStream(Func<TService, TQuery, CancellationToken, IAsyncEnumerable<T>> call) =>
		_list.Streams((s, q, request) => call(s, (TQuery)q!, request.Cancellation));

	public ListOperation<T, TService> UseStream(Func<TService, TQuery, RequestContext, CancellationToken, IAsyncEnumerable<T>> call) =>
		_list.Streams((s, q, request) => call(s, (TQuery)q!, request, request.Cancellation));
}

public sealed partial class ShowOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, RequestContext, ValueTask<T?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>
	/// Only for a user the authorization policy allows, with the loaded item as its resource: otherwise a challenge or a 403. It guards Show
	/// alone: give update, delete and actions their own.
	/// </summary>
	public ShowOperation<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	/// <summary>
	/// Keeps the answer on the server for <paramref name="lifetime"/>, with ASP.NET Core's output cache (call <c>app.UseOutputCache()</c> after
	/// <c>UseAuthorization()</c>). A create, update, patch, delete or action of this module evicts what it made stale, so the lifetime is
	/// only a limit. Only a JSON answer to a request with no user's identity (no <c>Authorization</c> header, no cookie) is kept, and one
	/// is kept for each <c>Accept</c> and query it was asked with.
	/// </summary>
	public ShowOperation<T, TId, TService> Cache(TimeSpan lifetime)
	{
		Stored = lifetime;
		return this;
	}

	/// <summary>
	/// The <c>Cache-Control</c> of a success of this operation, and of nothing else: an error answers none. Plumb never sets one itself, and does
	/// not know whether the answer is for one user: when it is, say <c>private</c> and add a <c>Vary</c> for what tells users apart (<c>Cookie</c>, <c>Authorization</c>).
	/// </summary>
	public ShowOperation<T, TId, TService> CacheControl(string directives)
	{
		CacheControlValue = Directives(directives);
		return this;
	}

	/// <summary>Null is a 404.</summary>
	public ShowOperation<T, TId, TService> Use(Func<TService, TId, T?> call) => Set((s, id, _) => new(call(s, id)));

	public ShowOperation<T, TId, TService> Use(Func<TService, TId, RequestContext, T?> call) => Set((s, id, r) => new(call(s, id, r)));

	public ShowOperation<T, TId, TService> UseAsync(Func<TService, TId, CancellationToken, ValueTask<T?>> call) =>
		Set((s, id, r) => call(s, id, r.Cancellation));

	public ShowOperation<T, TId, TService> UseAsync(Func<TService, TId, RequestContext, CancellationToken, ValueTask<T?>> call) =>
		Set((s, id, r) => call(s, id, r, r.Cancellation));

	private ShowOperation<T, TId, TService> Set(Func<TService, TId, RequestContext, ValueTask<T?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed partial class CreateOperation<T, TService> : Operation where T : class where TService : class
{
	/// <summary>
	/// A request that carries an <c>Idempotency-Key</c> runs once: the same key again is answered as the first time. Needs an
	/// <see cref="IIdempotencyStore"/>.
	/// </summary>
	public CreateOperation<T, TService> Idempotent()
	{
		Once = true;
		return this;
	}

	internal Func<TService, T, RequestContext, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>The call returns what was stored, with the id the service gave it.</summary>
	public CreateOperation<T, TService> Use(Func<TService, T, T> call) => Set((s, v, _) => new(call(s, v)));

	public CreateOperation<T, TService> Use(Func<TService, T, RequestContext, T> call) => Set((s, v, r) => new(call(s, v, r)));

	public CreateOperation<T, TService> UseResult(Func<TService, T, Result<T>> call) => Set((s, v, _) => new(call(s, v)));

	public CreateOperation<T, TService> UseResult(Func<TService, T, RequestContext, Result<T>> call) => Set((s, v, r) => new(call(s, v, r)));

	public CreateOperation<T, TService> UseAsync(Func<TService, T, RequestContext, CancellationToken, ValueTask<T>> call) =>
		Set(async (s, v, r) => await call(s, v, r, r.Cancellation).ConfigureAwait(false));

	public CreateOperation<T, TService> UseAsync(Func<TService, T, CancellationToken, ValueTask<T>> call) =>
		Set(async (s, v, r) => await call(s, v, r.Cancellation).ConfigureAwait(false));

	private CreateOperation<T, TService> Set(Func<TService, T, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed partial class UpdateOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, T, RequestContext, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>
	/// Only for an item in this state: otherwise a 409, and the default pages do not offer it. Needs Show, which loads the item.
	/// </summary>
	public UpdateOperation<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public UpdateOperation<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <summary>
	/// Only for a user the authorization policy allows, with the loaded item as its resource: otherwise a challenge or a 403, and the default pages
	/// do not offer it. Needs Show, which loads the item.
	/// </summary>
	public UpdateOperation<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	/// <summary>Null is a 404.</summary>
	public UpdateOperation<T, TId, TService> Use(Func<TService, TId, T, T?> call) => Set((s, id, v, _) => new(call(s, id, v)));

	public UpdateOperation<T, TId, TService> Use(Func<TService, TId, T, RequestContext, T?> call) => Set((s, id, v, r) => new(call(s, id, v, r)));

	public UpdateOperation<T, TId, TService> UseResult(Func<TService, TId, T, Result<T>> call) => Set((s, id, v, _) => new(call(s, id, v)));

	public UpdateOperation<T, TId, TService> UseResult(Func<TService, TId, T, RequestContext, Result<T>> call) => Set((s, id, v, r) => new(call(s, id, v, r)));

	public UpdateOperation<T, TId, TService> UseAsync(Func<TService, TId, T, RequestContext, CancellationToken, ValueTask<T?>> call) =>
		Set(async (s, id, v, r) => await call(s, id, v, r, r.Cancellation).ConfigureAwait(false));

	public UpdateOperation<T, TId, TService> UseAsync(Func<TService, TId, T, CancellationToken, ValueTask<T?>> call) =>
		Set(async (s, id, v, r) => await call(s, id, v, r.Cancellation).ConfigureAwait(false));

	private UpdateOperation<T, TId, TService> Set(Func<TService, TId, T, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed partial class DeleteOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, RequestContext, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <inheritdoc cref="UpdateOperation{T,TId,TService}.When(Func{T,bool})"/>
	public DeleteOperation<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public DeleteOperation<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <inheritdoc cref="ShowOperation{T,TId,TService}.Authorize(string)"/>
	public DeleteOperation<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	/// <summary>False is a 404.</summary>
	public DeleteOperation<T, TId, TService> Use(Func<TService, TId, bool> call) => Set((s, id, _) => new(call(s, id)));

	public DeleteOperation<T, TId, TService> Use(Func<TService, TId, RequestContext, bool> call) => Set((s, id, r) => new(call(s, id, r)));

	/// <summary>A delete that can say why not: a failed result is a 400 (409 for <see cref="Problems.Conflict"/>), null is a 404.</summary>
	public DeleteOperation<T, TId, TService> UseResult(Func<TService, TId, Result<T>?> call) => Set((s, id, _) => new(call(s, id)));

	public DeleteOperation<T, TId, TService> UseResult(Func<TService, TId, RequestContext, Result<T>?> call) => Set((s, id, r) => new(call(s, id, r)));

	public DeleteOperation<T, TId, TService> UseAsync(Func<TService, TId, CancellationToken, ValueTask<bool>> call) =>
		Set(async (s, id, r) => await call(s, id, r.Cancellation).ConfigureAwait(false));

	public DeleteOperation<T, TId, TService> UseAsync(Func<TService, TId, RequestContext, CancellationToken, ValueTask<bool>> call) =>
		Set(async (s, id, r) => await call(s, id, r, r.Cancellation).ConfigureAwait(false));

	private DeleteOperation<T, TId, TService> Set(Func<TService, TId, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

/// <summary>
/// An operation that is not CRUD. What the call returns decides the answer: <c>false</c> or <c>null</c> is a 404; nothing or <c>true</c> is a
/// 204; a value is a 200; a <see cref="Result{T}"/> or <see cref="ApplyOutcome{T}"/> is its value or a 400. A browser is redirected instead.
/// </summary>
public abstract class ActionOperation<TId, TService>(string name) : Operation where TService : class
{
	public string Name { get; } = name;
	internal virtual bool OnCollection => false;
	internal virtual ParameterInfo? InputParameter => null;
	// what the call returns, for the description
	internal Type Returns = typeof(void);
	// the action starts a job instead of calling its service (always, or when the client prefers async), for the description
	internal bool StartsJob;
	internal override bool HasCall => true;
}

public sealed partial class ItemAction<T, TId, TService>(string name) : ActionOperation<TId, TService>(name) where T : class where TService : class
{
	internal bool IsBulk;

	/// <summary>
	/// Also offers the action for several items at once: <c>POST /bulk/{action}</c> with an <c>id</c> field for each (a form) or
	/// <c>{"ids": [...]}</c> (JSON), up to 1000. Each is done on its own, in order; one that is not there or not allowed now is left and said so.
	/// The default list page gets a checkbox for each row and a button for the action.
	/// </summary>
	public ItemAction<T, TId, TService> Bulk()
	{
		IsBulk = true;
		return this;
	}

	/// <summary>
	/// A request that carries an <c>Idempotency-Key</c> runs once: the same key again is answered as the first time. Needs an
	/// <see cref="IIdempotencyStore"/>.
	/// </summary>
	public ItemAction<T, TId, TService> Idempotent()
	{
		Once = true;
		return this;
	}

	/// <inheritdoc cref="UpdateOperation{T,TId,TService}.When(Func{T,bool})"/>
	public ItemAction<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public ItemAction<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	internal Func<TService, TId, RequestContext, ValueTask<object?>>? Call;

	/// <inheritdoc cref="ShowOperation{T,TId,TService}.Authorize(string)"/>
	public ItemAction<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	public ItemAction<T, TId, TService> Use(Action<TService, TId> call) =>
		Set((s, id, _) =>
		{
			call(s, id);
			return new(true);
		});

	public ItemAction<T, TId, TService> Use<TResult>(Func<TService, TId, TResult> call) => Returning<TResult>().Set((s, id, _) => new(call(s, id)));

	public ItemAction<T, TId, TService> Use(Action<TService, TId, RequestContext> call) =>
		Set((s, id, r) =>
		{
			call(s, id, r);
			return new(true);
		});

	public ItemAction<T, TId, TService> Use<TResult>(Func<TService, TId, RequestContext, TResult> call) =>
		Returning<TResult>().Set((s, id, r) => new(call(s, id, r)));

	public ItemAction<T, TId, TService> UseAsync<TResult>(Func<TService, TId, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, id, r) => await call(s, id, r.Cancellation).ConfigureAwait(false));

	public ItemAction<T, TId, TService> UseAsync<TResult>(Func<TService, TId, RequestContext, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, id, r) => await call(s, id, r, r.Cancellation).ConfigureAwait(false));

	private ItemAction<T, TId, TService> Returning<TResult>()
	{
		Returns = typeof(TResult);
		return this;
	}

	private ItemAction<T, TId, TService> Set(Func<TService, TId, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed partial class InputAction<T, TInput, TId, TService>(string name) : ActionOperation<TId, TService>(
	name
), IInputAction<TId, TService> where T : class where TInput : class where TService : class
{
	/// <summary>
	/// A request that carries an <c>Idempotency-Key</c> runs once: the same key again is answered as the first time. Needs an
	/// <see cref="IIdempotencyStore"/>.
	/// </summary>
	public InputAction<T, TInput, TId, TService> Idempotent()
	{
		Once = true;
		return this;
	}

	/// <inheritdoc cref="UpdateOperation{T,TId,TService}.When(Func{T,bool})"/>
	public InputAction<T, TInput, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public InputAction<T, TInput, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <inheritdoc cref="ShowOperation{T,TId,TService}.Authorize(string)"/>
	public InputAction<T, TInput, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	private Func<TService, TId, TInput, RequestContext, ValueTask<object?>>? _call;
	private Func<TService, TId, TInput, RequestContext, ValueTask<object?>>? _async;

	internal override ParameterInfo InputParameter => BodyShape<TInput>.Parameter;

	public InputAction<T, TInput, TId, TService> Use(Action<TService, TId, TInput> call) =>
		Set((s, id, i, _) =>
		{
			call(s, id, i);
			return new(true);
		});

	public InputAction<T, TInput, TId, TService> Use<TResult>(Func<TService, TId, TInput, TResult> call) =>
		Returning<TResult>().Set((s, id, i, _) => new(call(s, id, i)));

	public InputAction<T, TInput, TId, TService> Use(Action<TService, TId, TInput, RequestContext> call) =>
		Set((s, id, i, r) =>
		{
			call(s, id, i, r);
			return new(true);
		});

	public InputAction<T, TInput, TId, TService> Use<TResult>(Func<TService, TId, TInput, RequestContext, TResult> call) =>
		Returning<TResult>().Set((s, id, i, r) => new(call(s, id, i, r)));

	public InputAction<T, TInput, TId, TService> UseAsync<TResult>(Func<TService, TId, TInput, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, id, i, r) => await call(s, id, i, r.Cancellation).ConfigureAwait(false));

	public InputAction<T, TInput, TId, TService> UseAsync<TResult>(Func<TService, TId, TInput, RequestContext, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, id, i, r) => await call(s, id, i, r, r.Cancellation).ConfigureAwait(false));

	private InputAction<T, TInput, TId, TService> Returning<TResult>()
	{
		Returns = typeof(TResult);
		return this;
	}

	private InputAction<T, TInput, TId, TService> Set(Func<TService, TId, TInput, RequestContext, ValueTask<object?>> call)
	{
		_call = call;
		return this;
	}

	Task IInputAction<TId, TService>.RunAsync(IInputRunner<TId, TService> runner) =>
		runner.RunAsync(runner.PreferAsync && _async is not null ? _async : _call!);
}

// lets the mapper reach TInput without reflection
internal interface IInputAction<TId, TService> where TService : class
{
	Task RunAsync(IInputRunner<TId, TService> runner);
}

internal interface IInputRunner<TId, TService> where TService : class
{
	// the client sent Prefer: respond-async
	bool PreferAsync { get; }

	Task RunAsync<TInput>(Func<TService, TId, TInput, RequestContext, ValueTask<object?>> call) where TInput : class;
}

public sealed partial class CollectionAction<TId, TService>(string name) : ActionOperation<TId, TService>(name) where TService : class
{
	/// <summary>
	/// A request that carries an <c>Idempotency-Key</c> runs once: the same key again is answered as the first time. Needs an
	/// <see cref="IIdempotencyStore"/>.
	/// </summary>
	public CollectionAction<TId, TService> Idempotent()
	{
		Once = true;
		return this;
	}

	internal Func<TService, RequestContext, ValueTask<object?>>? Call;
	internal override bool OnCollection => true;

	public CollectionAction<TId, TService> Use(Action<TService> call) =>
		Set((s, _) =>
		{
			call(s);
			return new(true);
		});

	public CollectionAction<TId, TService> Use<TResult>(Func<TService, TResult> call) => Returning<TResult>().Set((s, _) => new(call(s)));

	public CollectionAction<TId, TService> Use(Action<TService, RequestContext> call) =>
		Set((s, r) =>
		{
			call(s, r);
			return new(true);
		});

	public CollectionAction<TId, TService> Use<TResult>(Func<TService, RequestContext, TResult> call) => Returning<TResult>().Set((s, r) => new(call(s, r)));

	public CollectionAction<TId, TService> UseAsync<TResult>(Func<TService, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, r) => await call(s, r.Cancellation).ConfigureAwait(false));

	public CollectionAction<TId, TService> UseAsync<TResult>(Func<TService, RequestContext, CancellationToken, ValueTask<TResult>> call) =>
		Returning<TResult>().Set(async (s, r) => await call(s, r, r.Cancellation).ConfigureAwait(false));

	private CollectionAction<TId, TService> Returning<TResult>()
	{
		Returns = typeof(TResult);
		return this;
	}

	private CollectionAction<TId, TService> Set(Func<TService, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

// a ParameterInfo of a given type, for ApiExplorer: it describes a body by the parameter that would have bound it
internal static class BodyShape<TValue> where TValue : class
{
	public static ParameterInfo Parameter { get; } = ((Action<TValue>)Body).Method.GetParameters()[0];

	private static void Body(TValue body)
	{ }
}

/// <summary>What <see cref="Operation.Deprecated"/> announces, as the header values it sends.</summary>
internal sealed class Deprecation(DateTimeOffset since, DateTimeOffset sunset, Uri? documentation)
{
	// RFC 9745: a structured field Date, the seconds since the epoch after an @
	private readonly string _deprecation = "@" + since.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

	// RFC 8594: an HTTP-date
	private readonly string _sunset = sunset.ToUniversalTime().ToString("r", System.Globalization.CultureInfo.InvariantCulture);

	private readonly string? _link = documentation is null ? null : $"<{documentation.OriginalString}>; rel=\"deprecation\"";

	public void Apply(HttpResponse response)
	{
		response.Headers["Deprecation"] = _deprecation;
		response.Headers["Sunset"] = _sunset;
		if (_link is not null)
			response.Headers.Append("Link", _link);
	}
}
