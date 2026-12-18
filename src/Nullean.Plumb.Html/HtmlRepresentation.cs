using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Nullean.Plumb.Html;

internal sealed class HtmlRepresentation(HtmlViews views, IEnumerable<IHeadContent> head, HtmxOptions? htmx = null, FormTimeZone? zone = null) : IRepresentation
{
	public string Type => "text";
	public string Subtype => "html";
	public int Preference => 0;
	public bool HandlesForms => true;

	public bool CanRead(HttpRequest request) => request.HasFormContentType;

	public async ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class
	{
		if (views.Find<T>() is not { } view)
			return new Bound<T>(null, Problems.Of(StatusCodes.Status415UnsupportedMediaType, "This route does not read forms."), []);
		IFormCollection form;
		try
		{
			form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		}
		catch (InvalidDataException)
		{
			// past FormOptions' limits: too many fields, or one too large
			return new Bound<T>(null, Problems.BadRequest("The form is too large.", null), []);
		}
		if (
			form.Files.Count > 0 &&
			view.Fields.Where(f => f.Kind == InputKind.File).Select(f => f.Name).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } named
		)
		{
			var (saved, problem) = await KeepFiles(context, form, named).ConfigureAwait(false);
			if (problem is not null)
				return new Bound<T>(null, problem, []);
			form = new StoredForm(form.ToDictionary(p => p.Key, p => p.Value), form.Files, saved);
			var ledger = new FileLedger();
			ledger.Kept.AddRange(saved.Values.Select(f => f.Key));
			// what the record had in a field that was given a new file, if it is the same record being edited
			if (current is not null)
				ledger.Replaced.AddRange(
					view
						.Fields
						.Where(f => f.Kind == InputKind.File && saved.ContainsKey(f.Name))
						.Select(f => f.Key?.Invoke(current))
						.OfType<string>()
						.Where(k => !ledger.Kept.Contains(k))
				);
			context.Items[Ledger] = ledger;
		}
		// a form half filled in is checked with the rows it has, the empty ones too, so a message lands on the row it is about
		if (IsLiveCheck(context))
			form = new FormCollection(new Dictionary<string, StringValues>(form) { [FormReader.RowField] = "check" });
		FormRead<T> read;
		using (zone?.Enter(context))
			read = view.Read(current ?? view.Empty(), form);
		context.Items[RowKeys] = read.Rows;
		return new Bound<T>(read.Value, null, read.Errors) { Redisplay = read.Redisplay };
	}

	// the files of the file inputs the form has, handed to the store: a file posted under any other name is not read, and one that is too large is refused before any is kept
	private static async Task<(Dictionary<string, StoredFile> Saved, Microsoft.AspNetCore.Mvc.ProblemDetails? Problem)> KeepFiles(
		HttpContext context,
		IFormCollection form,
		HashSet<string> named
	)
	{
		var saved = new Dictionary<string, StoredFile>(StringComparer.Ordinal);
		var options = context.RequestServices.GetService<FileOptions>() ??
			throw new InvalidOperationException("A form has a file input and files are not set up: call WithFiles(folder) on the builder of AddHtml().");
		var store = context.RequestServices.GetRequiredService<IFileStore>();
		var chosen = form.Files.Where(f => f.Length > 0 && named.Contains(f.Name)).ToArray();
		if (chosen.FirstOrDefault(f => f.Length > options.MaxBytes) is { } big)
			return (saved, Problems.Of(
				StatusCodes.Status413PayloadTooLarge,
				$"A file is at most {options.MaxBytes:N0} bytes.",
				$"'{Path.GetFileName(big.FileName)}' is {big.Length:N0}."
			));
		foreach (var file in chosen)
		{
			await using var content = file.OpenReadStream();
			saved[file.Name] = await store.SaveAsync(content, file.FileName, file.ContentType, context.RequestAborted).ConfigureAwait(false);
		}
		return (saved, null);
	}

	private bool IsLiveCheck(HttpContext context) =>
		htmx is not null && context.Request.Headers.ContainsKey("HX-Request") && context.Request.Query.ContainsKey("field") && context
			.Request
			.Path
			.Value?.EndsWith("/_validate", StringComparison.Ordinal) == true;

	private static readonly object Ledger = new();

	// the request is over: a reply that stored what was posted keeps the new files and lets go of the ones they replaced; any other lets go of what was kept for it
	private static async Task Settle<T>(HttpContext context, Reply<T> reply) where T : class
	{
		if (context.Items[Ledger] is not FileLedger ledger || context.RequestServices.GetService<IFileStore>() is not { } store)
			return;
		var stored = reply is Reply<T>.Created or Reply<T>.Changed or Reply<T>.Accepted;
		foreach (var key in stored ? ledger.Replaced : ledger.Kept)
		{
			try
			{
				await store.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb.Html.Files").LogWarning(
					e,
					"A file that nothing refers to could not be removed."
				);
			}
		}
		context.Items.Remove(Ledger);
	}

	// from reading a form to showing it again, within one request
	private static readonly object RowKeys = new();

	public async Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
	{
		using (zone?.Enter(context))
		using (Texts.Enter(context))
		using (Pickers.Enter(await ChoicesFor(context, reply).ConfigureAwait(false)))
		using (FileLinks.Enter(context))
		{
			await WriteWithin(context, reply).ConfigureAwait(false);
			await Settle(context, reply).ConfigureAwait(false);
		}
	}

	// only a reply that is a page has fields to show
	private ValueTask<LoadedChoices?> ChoicesFor<T>(HttpContext context, Reply<T> reply) where T : class
	{
		if (reply is not (Reply<T>.Listed or Reply<T>.Streamed or Reply<T>.Shown or Reply<T>.Editing or Reply<T>.Rejected or Reply<T>.Checked))
			return default;
		var records = reply switch
		{
			Reply<T>.Listed l => l.Items,
			Reply<T>.Shown s => [s.Item],
			Reply<T>.Editing { Item: { } item } => [item],
			Reply<T>.Rejected { Attempted: { } attempted } => [attempted],
			Reply<T>.Checked c => [c.Value],
			_ => []
		};
		var fields = views.Find<T>()?.Fields;
		return Pickers.LoadAsync(
			context,
			typeof(T),
			property => fields?.FirstOrDefault(f => f.Name == property) is { } field ? records.Select(r => field.Value(r)).OfType<string>() : []
		);
	}

	private async Task WriteWithin<T>(HttpContext context, Reply<T> reply) where T : class
	{
		// a page shows a whole list, so a streamed one is gathered first
		if (reply is Reply<T>.Streamed streamed)
		{
			var items = new List<T>();
			await foreach (var item in streamed.Items.WithCancellation(context.RequestAborted).ConfigureAwait(false))
				items.Add(item);
			reply = new Reply<T>.Listed(items);
		}
		// only a page with buttons needs to know who may press them
		var operations = reply switch
		{
			Reply<T>.Listed => await Permissions.For(context, null).ConfigureAwait(false),
			Reply<T>.Shown shown => await Permissions.For(context, shown.Item).ConfigureAwait(false),
			_ => new ModuleOperations(false, false, false, [], [])
		};
		await Write(context, reply, operations).ConfigureAwait(false);
	}

	// a row's menu offers what its item allows (its When, its policy), so each is asked; only the default page has such a menu
	private static async Task<IReadOnlyList<ModuleOperations>> RowOperations<T>(
		HttpContext context,
		IReadOnlyList<T> items,
		ModuleOperations all
	) where T : class
	{
		if (!all.Update && !all.Delete && all.ItemActions.Count == 0)
			return [];
		var rows = new List<ModuleOperations>(items.Count);
		foreach (var item in items)
			rows.Add(await Permissions.For(context, item).ConfigureAwait(false));
		return rows;
	}

	// what Show tagged the item with (its ETag), which a delete has to send back
	private static string? Version(HttpContext context) =>
		context.Response.Headers.ETag.ToString() is { Length: > 2 } tag && tag[0] == '"' && tag[^1] == '"' ? Uri.UnescapeDataString(tag[1..^1]) : null;

	// the same address in markdown, for a client that asks for it by Accept
	private static void Alternate(HttpContext context) =>
		context.Response.Headers.Append("Link", $"<{context.Request.PathBase}{context.Request.Path}>; rel=\"alternate\"; type=\"text/markdown\"");

	private async Task Write<T>(HttpContext context, Reply<T> reply, ModuleOperations operations) where T : class
	{
		var module = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>();
		var path = module?.Path(context) ?? context.Request.PathBase.Value ?? "";
		var view = views.Find<T>();

		string? Link(T item) => module?.ItemPath(context, item) ?? (view?.Id is { } id ? $"{path}/{id(item)}" : null);

		if (htmx is not null && InPlace.Asked(context) && await InPlaceReply(context, reply).ConfigureAwait(false))
			return;

		switch (reply)
		{
			case Reply<T>.Created created:
				Flash.Set(context, Warnings(created.Notices));
				SeeOther(context, created.Location);
				return;
			case Reply<T>.Changed changed:
				Flash.Set(context, Warnings(changed.Notices));
				SeeOther(context, changed.Location);
				return;
			case Reply<T>.Removed removed:
				SeeOther(context, removed.Location);
				return;
			// a browser follows the run on its status page, or goes back to where it was when there is nothing to follow
			case Reply<T>.Accepted accepted:
				SeeOther(context, accepted.Location ?? accepted.Back);
				return;
			case Reply<T>.Listed listed when view is not null:
				{
					Alternate(context);
					var model = new ListModel<T>(listed.Items, CsrfToken.For(context))
					{
						Allowed = operations,
						Rows = view.ListPage is null ? await RowOperations(context, listed.Items, operations).ConfigureAwait(false) : [],
						Enhanced = htmx is not null,
						At = At(context.Request),
						NextPage = listed.Next is { } next ? NextPage(context.Request, next) : null,
						Listing = new Listing(path, module?.Query ?? [], context.Request.Query, htmx)
						{
							Total = listed.Total,
							Previous = listed.Previous,
							Jump = listed.Jump
						}
					};
					var page = view.ListPage is { } own
						? await own(model, context).ConfigureAwait(false)
						: new PageView(new HtmlSlice(DefaultPages.List(view, model, operations, path, Link)), model);
					await Render(context, view.Title, page, StatusCodes.Status200OK).ConfigureAwait(false);
					return;
				}
			case Reply<T>.Shown shown when view is not null:
				{
					Alternate(context);
					var model = new ShowModel<T>(shown.Item, CsrfToken.For(context))
					{
						Allowed = operations,
						Enhanced = htmx is not null,
						At = At(context.Request)
					};
					var page = view.ShowPage is { } own
						? await own(model, context).ConfigureAwait(false)
						: new PageView(new HtmlSlice(DefaultPages.Show(view, model, operations, path, Link, Version(context))), model);
					await Render(context, view.Title, page, StatusCodes.Status200OK).ConfigureAwait(false);
					return;
				}
			case Reply<T>.Editing editing when view is not null:
				await Form(context, view, editing.Item ?? view.Empty(), editing.Target, [], StatusCodes.Status200OK).ConfigureAwait(false);
				return;
			case Reply<T>.Confirming confirming when view is not null:
				{
					var name = view.Fields.Count > 0 ? view.Fields[0].Value(confirming.Item) : null;
					var slice = new HtmlSlice(DefaultPages.Confirm(name is { Length: > 0 } ? name : view.Title, confirming.Target, CsrfToken.For(context)));
					await Render(context, view.Title, new PageView(slice, null), StatusCodes.Status200OK).ConfigureAwait(false);
					return;
				}
			case Reply<T>.Rejected { Target: { } target, Attempted: { } attempted } rejected when view is not null:
				var status = Problems.Status(rejected.Violations, StatusCodes.Status422UnprocessableEntity);
				await Form(context, view, attempted, target, rejected.Violations, status).ConfigureAwait(false);
				return;
			case Reply<T>.Rejected rejected:
				{
					var messages = rejected.Violations.Where(v => v.Severity == Severity.Error).Select(v => v.Message);
					var page = DefaultPages.Problem("That could not be done.", messages, rejected.Target?.Cancel ?? path);
					var refused = Problems.Status(rejected.Violations, StatusCodes.Status422UnprocessableEntity);
					await Render(context, "Not done", new PageView(new HtmlSlice(page), null), refused).ConfigureAwait(false);
					return;
				}
			case Reply<T>.Checked { Target: { } checkedAt } check when view is not null && IsLiveCheck(context):
				await Live(context, view, check.Value, checkedAt, check.Violations).ConfigureAwait(false);
				return;
			case Reply<T>.Checked check:
				{
					var messages = check.Violations.Where(v => v.Severity == Severity.Error).Select(v => v.Message).ToArray();
					if (messages.Length == 0)
					{
						context.Response.StatusCode = StatusCodes.Status204NoContent;
						return;
					}
					var page = DefaultPages.Problem("That would not be accepted.", messages, path);
					var refused = Problems.Status(check.Violations, StatusCodes.Status422UnprocessableEntity);
					await Render(context, "Not accepted", new PageView(new HtmlSlice(page), null), refused).ConfigureAwait(false);
					return;
				}
			case Reply<T>.Failed failed:
				{
					var title = failed.Problem.Title ?? "Something went wrong.";
					var page = DefaultPages.Problem(title, failed.Problem.Detail is { } detail ? [detail] : [], path.Length == 0 ? "/" : path);
					var code = failed.Problem.Status ?? StatusCodes.Status400BadRequest;
					await Render(context, title, new PageView(new HtmlSlice(page), null), code).ConfigureAwait(false);
					return;
				}
			default:
				throw new InvalidOperationException($"HTML has no page for {typeof(T).Name}: was AddHtml() generated in this project?");
		}
	}

	// what a button that acts in place is answered with when the answer is not just another page
	private static async ValueTask<bool> InPlaceReply<T>(HttpContext context, Reply<T> reply) where T : class
	{
		var back = InPlace.Back(context.Request);
		switch (reply)
		{
			case Reply<T>.Changed changed when back is not null:
				Flash.Set(context, Warnings(changed.Notices));
				SeeOther(context, back);
				return true;
			case Reply<T>.Removed removed when back is not null:
				if (InPlace.Gone(context.Request, back))
					context.Response.Headers["HX-Redirect"] = removed.Location;
				else
					SeeOther(context, back);
				return true;
			case Reply<T>.Rejected rejected:
				await Refuse(
					context,
					Problems.Status(rejected.Violations, StatusCodes.Status422UnprocessableEntity),
					rejected.Violations.Where(v => v.Severity == Severity.Error).Select(v => v.Message)
				).ConfigureAwait(false);
				return true;
			case Reply<T>.Failed failed:
				await Refuse(context, failed.Problem.Status, [failed.Problem.Detail ?? failed.Problem.Title ?? "Something went wrong."]).ConfigureAwait(false);
				return true;
			default:
				return false;
		}
	}

	// nothing is replaced: an error page would take the region's place. htmx only reads an answer it would swap, so one it would not is a 422
	private static Task Refuse(HttpContext context, int? status, IEnumerable<string> messages)
	{
		context.Response.StatusCode = status is StatusCodes.Status409Conflict or StatusCodes.Status412PreconditionFailed
			? status.Value
			: StatusCodes.Status422UnprocessableEntity;
		context.Response.Headers["HX-Reswap"] = "none";
		context.Response.Headers.Append("Vary", "HX-Request");
		context.Response.ContentType = "text/html; charset=utf-8";
		using var text = new StringWriter(CultureInfo.InvariantCulture);
		Markup.NoticeArea(Markup.Refusals(messages), outOfBand: true).WriteTo(text, System.Text.Encodings.Web.HtmlEncoder.Default);
		return context.Response.WriteAsync(text.ToString(), context.RequestAborted);
	}

	private async Task Form<T>(
		HttpContext context,
		EntityView<T> view,
		T value,
		FormTarget target,
		IReadOnlyList<Violation> violations,
		int status
	) where T : class
	{
		var page = await FormPage(context, view, value, target, violations).ConfigureAwait(false);
		await Render(context, view.Title, page, status, [.. Warnings(violations).Select(w => w.Message)]).ConfigureAwait(false);
	}

	private async ValueTask<PageView> FormPage<T>(
		HttpContext context,
		EntityView<T> view,
		T value,
		FormTarget target,
		IReadOnlyList<Violation> violations
	) where T : class
	{
		var errors = violations
			.Where(v => v.Severity == Severity.Error)
			.GroupBy(v => v.Member ?? v.ConstraintId ?? "")
			.ToDictionary(g => g.Key, g => g.Select(v => v.Message).ToArray());
		var csrf = CsrfToken.For(context);
		var shape = new Form<T>(value, errors, target, view.Fields, csrf);
		if (context.Items[RowKeys] is IReadOnlyDictionary<string, IReadOnlyList<string>> rows)
			shape = shape with { Rows = rows };
		var model = new FormModel<T>(shape, csrf) { Enhanced = htmx is not null };
		return view.FormPage is { } own
			? await own(model, context).ConfigureAwait(false)
			: new PageView(new HtmlSlice(DefaultPages.Form(model, htmx is null ? null : new FormEnhancement(target.Action))), model);
	}

	// the form as it would be shown now, of which only the messages are sent
	private async Task Live<T>(HttpContext context, EntityView<T> view, T value, FormTarget target, IReadOnlyList<Violation> violations) where T : class
	{
		var page = await FormPage(context, view, value, target, violations).ConfigureAwait(false);
		page.Slice.HttpContext = context;
		using var text = new StringWriter(CultureInfo.InvariantCulture);
		await page.Slice.RenderAsync(text, cancellationToken: context.RequestAborted).ConfigureAwait(false);
		var messages = LiveMessages.From(
			text.ToString(),
			context.Request.Query["field"].ToString(),
			await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false),
			new FormEnhancement(target.Action)
		);
		context.Response.Headers.Append("Vary", "HX-Request");
		context.Response.ContentType = "text/html; charset=utf-8";
		await context.Response.WriteAsync(messages, context.RequestAborted).ConfigureAwait(false);
	}

	private static IReadOnlyList<Violation> Warnings(IReadOnlyList<Violation> violations) => [.. violations.Where(v => v.Severity != Severity.Error)];

	// this request again, one page further
	private static string NextPage(HttpRequest request, string cursor)
	{
		var query = request
			.Query
			.Where(q => !q.Key.Equals("cursor", StringComparison.OrdinalIgnoreCase))
			.SelectMany(q => q.Value, (q, value) => new KeyValuePair<string, string?>(q.Key, value));
		return request.PathBase + request.Path + QueryString.Create(query.Append(new("cursor", cursor))).ToUriComponent();
	}

	private static string? At(HttpRequest request) =>
		HttpMethods.IsGet(request.Method) ? request.PathBase.ToUriComponent() + request.Path.ToUriComponent() + request.QueryString.ToUriComponent() : null;

	private static void SeeOther(HttpContext context, string location)
	{
		context.Response.StatusCode = StatusCodes.Status303SeeOther;
		context.Response.Headers.Location = location;
	}

	private Task Render(HttpContext context, string title, PageView view, int status, IReadOnlyList<string>? warnings = null) =>
		HtmlPages.Render(context, views, head, title, view, status, warnings);
}
