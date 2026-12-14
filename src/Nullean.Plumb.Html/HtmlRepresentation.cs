using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using RazorSlices;

namespace Nullean.Plumb.Html;

internal sealed class HtmlRepresentation(HtmlViews views, IEnumerable<IHeadContent> head) : IRepresentation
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
		var read = view.Read(current ?? view.Empty(), form);
		context.Items[RowKeys] = read.Rows;
		return new Bound<T>(read.Value, null, read.Errors) { Redisplay = read.Redisplay };
	}

	// from reading a form to showing it again, within one request
	private static readonly object RowKeys = new();

	public async Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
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

	private Task Write<T>(HttpContext context, Reply<T> reply, ModuleOperations operations) where T : class
	{
		var module = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>();
		var path = context.Request.PathBase + (module?.BasePath ?? "");
		var view = views.Find<T>();

		switch (reply)
		{
			case Reply<T>.Created created:
				Flash.Set(context, Warnings(created.Notices));
				return SeeOther(context, created.Location);
			case Reply<T>.Changed changed:
				Flash.Set(context, Warnings(changed.Notices));
				return SeeOther(context, changed.Location);
			case Reply<T>.Removed removed:
				return SeeOther(context, removed.Location);
			case Reply<T>.Listed listed when view is not null:
				{
					var model = new ListModel<T>(listed.Items, CsrfToken.For(context))
					{
						Allowed = operations,
						NextPage = listed.Next is { } next ? NextPage(context.Request, next) : null
					};
					var slice = view.ListPage?.Invoke(model) ?? new HtmlSlice(DefaultPages.List(view, model, operations, path));
					return Render(context, view.Title, slice, StatusCodes.Status200OK);
				}
			case Reply<T>.Shown shown when view is not null:
				{
					var model = new ShowModel<T>(shown.Item, CsrfToken.For(context)) { Allowed = operations };
					var slice = view.ShowPage?.Invoke(model) ?? new HtmlSlice(DefaultPages.Show(view, model, operations, path));
					return Render(context, view.Title, slice, StatusCodes.Status200OK);
				}
			case Reply<T>.Editing editing when view is not null:
				return Form(context, view, editing.Item ?? view.Empty(), editing.Target, [], StatusCodes.Status200OK);
			case Reply<T>.Confirming confirming when view is not null:
				{
					var name = view.Fields.Count > 0 ? view.Fields[0].Value(confirming.Item) : null;
					var slice = new HtmlSlice(DefaultPages.Confirm(name is { Length: > 0 } ? name : view.Title, confirming.Target, CsrfToken.For(context)));
					return Render(context, view.Title, slice, StatusCodes.Status200OK);
				}
			case Reply<T>.Rejected { Target: { } target, Attempted: { } attempted } rejected when view is not null:
				return Form(
					context,
					view,
					attempted,
					target,
					rejected.Violations,
					Problems.Status(rejected.Violations, StatusCodes.Status422UnprocessableEntity)
				);
			case Reply<T>.Rejected rejected:
				{
					var messages = rejected.Violations.Where(v => v.Severity == Severity.Error).Select(v => v.Message);
					var page = DefaultPages.Problem("That could not be done.", messages, rejected.Target?.Cancel ?? path);
					return Render(context, "Not done", new HtmlSlice(page), Problems.Status(rejected.Violations, StatusCodes.Status422UnprocessableEntity));
				}
			case Reply<T>.Failed failed:
				{
					var title = failed.Problem.Title ?? "Something went wrong.";
					var page = DefaultPages.Problem(title, failed.Problem.Detail is { } detail ? [detail] : [], path.Length == 0 ? "/" : path);
					return Render(context, title, new HtmlSlice(page), failed.Problem.Status ?? StatusCodes.Status400BadRequest);
				}
			default:
				throw new InvalidOperationException($"HTML has no page for {typeof(T).Name}: was AddHtml() generated in this project?");
		}
	}

	private Task Form<T>(HttpContext context, EntityView<T> view, T value, FormTarget target, IReadOnlyList<Violation> violations, int status) where T : class
	{
		var errors = violations
			.Where(v => v.Severity == Severity.Error)
			.GroupBy(v => v.Member ?? v.ConstraintId ?? "")
			.ToDictionary(g => g.Key, g => g.Select(v => v.Message).ToArray());
		var csrf = CsrfToken.For(context);
		var shape = new Form<T>(value, errors, target, view.Fields, csrf);
		if (context.Items[RowKeys] is IReadOnlyDictionary<string, IReadOnlyList<string>> rows)
			shape = shape with { Rows = rows };
		var model = new FormModel<T>(shape, csrf);
		var slice = view.FormPage?.Invoke(model) ?? new HtmlSlice(DefaultPages.Form(model));
		var warnings = Warnings(violations);
		return Render(context, view.Title, warnings.Count == 0 ? slice : new NoticedSlice([.. warnings.Select(w => w.Message)], slice), status);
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

	private static Task SeeOther(HttpContext context, string location)
	{
		context.Response.StatusCode = StatusCodes.Status303SeeOther;
		context.Response.Headers.Location = location;
		return Task.CompletedTask;
	}

	// htmx asking for a part of the page gets the fragment; a boosted navigation is a whole page like any other
	private Task Render(HttpContext context, string title, RazorSlice body, int status)
	{
		context.Response.Headers.Append("Vary", "HX-Request");
		var headers = context.Request.Headers;
		var fragment = headers["HX-Request"] != StringValues.Empty && headers["HX-Boosted"] == StringValues.Empty;
		if (Flash.Take(context) is { Count: > 0 } notices)
			body = new NoticedSlice(notices, body);
		var page = fragment ? body : Wrap(WithHead(context, new Page(title, body)));
		return Results.RazorSlice(page, status).ExecuteAsync(context);
	}

	private Page WithHead(HttpContext context, Page page)
	{
		var content = new HtmlContentBuilder().AppendHtml(page.Head);
		foreach (var more in head)
			_ = content.AppendHtml(more.Render(context));
		return page with { Head = content };
	}

	private RazorSlice Wrap(Page page) => views.Layout?.Invoke(page) ?? new DefaultLayout(page);
}
