using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Html;

// `Accept: text/markdown` (or `/notes/1.md`) for a show page and a list, written from the same field information as the HTML pages: what an
// agent, a terminal or a tool that reads text prefers to a page of markup. It reads only. Anything else (a write, a problem, a stream) is
// answered as JSON would answer it, since a client that asked for text is still owed the status and the body of what happened.
internal sealed class MarkdownRepresentation(HtmlViews views, IServiceProvider services) : IRepresentation
{
	public string Type => "text";
	public string Subtype => "markdown";
	// after HTML and JSON: only asked for by name, never what a bare `*/*` gets
	public int Preference => 20;
	public bool HandlesForms => false;

	public bool CanRead(HttpRequest request) => false;

	public ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class =>
		new(new Bound<T>(null, Problems.Of(StatusCodes.Status415UnsupportedMediaType, "Markdown is for reading; send JSON or a form."), []));

	public async Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
	{
		if (views.Find<T>() is not { } view)
		{
			await Fallback(context, reply).ConfigureAwait(false);
			return;
		}
		var module = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>();
		var path = module?.Path(context) ?? context.Request.PathBase.Value ?? "";
		switch (reply)
		{
			case Reply<T>.Shown shown:
				await Send(context, Show(view, shown.Item)).ConfigureAwait(false);
				return;
			case Reply<T>.Listed listed:
				await Send(
					context,
					List(view, listed.Items, item => module?.ItemPath(context, item) ?? (view.Id is { } id ? $"{path}/{id(item)}" : null), listed.Total)
				).ConfigureAwait(false);
				return;
			case Reply<T>.Streamed streamed:
				{
					var items = new List<T>();
					await foreach (var item in streamed.Items.WithCancellation(context.RequestAborted).ConfigureAwait(false))
						items.Add(item);
					await WriteAsync(context, new Reply<T>.Listed(items)).ConfigureAwait(false);
					return;
				}
			default:
				await Fallback(context, reply).ConfigureAwait(false);
				return;
		}
	}

	private Task Fallback<T>(HttpContext context, Reply<T> reply) where T : class =>
		services.GetServices<IRepresentation>().FirstOrDefault(r => r.Subtype == "json") is { } json
			? json.WriteAsync(context, reply)
			: Problems.WriteAsync(context, Problems.Of(StatusCodes.Status406NotAcceptable, "There is no markdown for this.", "Ask for application/json."));

	private static Task Send(HttpContext context, string markdown)
	{
		context.Response.ContentType = "text/markdown; charset=utf-8";
		return context.Response.WriteAsync(markdown, context.RequestAborted);
	}

	internal static string Show<T>(EntityView<T> view, T item) where T : class
	{
		var fields = view.Fields.Where(f => f.Nested is null && f.Kind != InputKind.Password).ToArray();
		var text = new StringBuilder();
		var heading = fields.FirstOrDefault() is { } first ? Line(FieldRendering.Display(first, item)) : "";
		_ = text.Append("# ").Append(heading.Length == 0 ? Escape(view.Title) : heading).Append("\n\n");
		foreach (var field in fields)
			_ = text.Append("- **").Append(Escape(field.Label)).Append(":** ").Append(Line(FieldRendering.Display(field, item))).Append('\n');
		return text.ToString();
	}

	internal static string List<T>(EntityView<T> view, IReadOnlyList<T> items, Func<T, string?> link, long? total) where T : class
	{
		var columns = view.Fields.Where(f => f.Nested is null && f.Kind != InputKind.Password).Take(4).ToArray();
		var text = new StringBuilder("# ").Append(Escape(view.Title)).Append("\n\n");
		if (total is { } count)
			_ = text.Append(count).Append(" in all.\n\n");
		if (columns.Length == 0 || items.Count == 0)
			return text.Append(items.Count == 0 ? "Nothing here.\n" : "").ToString();
		_ = text.Append("| ").Append(string.Join(" | ", columns.Select(c => Cell(c.Label)))).Append(" |\n");
		_ = text.Append('|').Append(string.Concat(columns.Select(_ => " --- |"))).Append('\n');
		foreach (var item in items)
		{
			var cells = columns.Select((c, i) =>
			{
				var value = Cell(FieldRendering.Display(c, item));
				// the first column is the way in to the item
				return i == 0 && link(item) is { } href && value.Length > 0 ? $"[{value}]({Address(href)})" : value;
			});
			_ = text.Append("| ").Append(string.Join(" | ", cells)).Append(" |\n");
		}
		return text.ToString();
	}

	// one line, with what markdown would read as markup written as text
	internal static string Escape(string? value)
	{
		if (string.IsNullOrEmpty(value))
			return "";
		var text = new StringBuilder(value.Length + 4);
		foreach (var c in value)
		{
			if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '#' or '!')
				_ = text.Append('\\');
			_ = text.Append(c);
		}
		return text.ToString();
	}

	internal static string Line(string? value) => Escape(value).ReplaceLineEndings(" ").Trim();

	internal static string Cell(string? value) => Line(value);

	// a closing parenthesis or a space would end the link
	private static string Address(string href) => href.Replace(" ", "%20", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);
}
