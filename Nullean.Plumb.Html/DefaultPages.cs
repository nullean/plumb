using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

// what a type gets before anyone writes a .cshtml: a fragment, like every page, so the app's layout wraps it
internal static class DefaultPages
{
	public static IHtmlContent List<T>(EntityView<T> view, ListModel<T> model, ModuleOperations operations, string path) where T : class
	{
		var page = new HtmlContentBuilder().AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(view.Title)}</h1>");
		if (operations.Create)
			_ = page.AppendHtml($"<p><a class=\"btn\" href=\"{Markup.Encode(path)}/new\">New</a></p>");
		foreach (var action in operations.CollectionActions)
			_ = page.AppendHtml(model.Button($"{path}/{action}", Markup.Humanize(action)));

		if (model.Items.Count == 0)
			return page.AppendHtml("<p class=\"empty\">Nothing here yet.</p></main>");

		var columns = view.Fields.Take(4).ToArray();
		_ = page.AppendHtml("<table><thead><tr>");
		foreach (var column in columns)
			_ = page.AppendHtml($"<th scope=\"col\">{Markup.Encode(column.Label)}</th>");
		_ = page.AppendHtml("</tr></thead><tbody>");
		foreach (var item in model.Items)
		{
			_ = page.AppendHtml("<tr>");
			for (var i = 0; i < columns.Length; i++)
			{
				var text = Markup.Encode(columns[i].Value(item));
				// the first column is the way in to the item
				var cell = i == 0 && view.Id is { } id
					? $"<a href=\"{Markup.Encode(path)}/{Markup.Encode(id(item))}\">{(text.Length == 0 ? "(untitled)" : text)}</a>"
					: text;
				_ = page.AppendHtml($"<td>{cell}</td>");
			}
			_ = page.AppendHtml("</tr>");
		}
		return page.AppendHtml("</tbody></table></main>");
	}

	public static IHtmlContent Show<T>(EntityView<T> view, ShowModel<T> model, ModuleOperations operations, string path) where T : class
	{
		var item = view.Id is { } id ? $"{path}/{id(model.Item)}" : path;
		var page = new HtmlContentBuilder().AppendHtml(
			$"<main id=\"main\"><h1>{Markup.Encode((view.Fields.Count > 0 ? view.Fields[0].Value(model.Item) : null) ?? view.Title)}</h1><dl>"
		);
		foreach (var field in view.Fields)
			_ = page.AppendHtml($"<dt>{Markup.Encode(field.Label)}</dt><dd>{Markup.Encode(field.Value(model.Item))}</dd>");
		_ = page.AppendHtml("</dl><div class=\"actions\">");
		if (operations.Update)
			_ = page.AppendHtml($"<a class=\"btn\" href=\"{Markup.Encode(item)}/edit\">Edit</a>");
		foreach (var action in operations.ItemActions)
			_ = page.AppendHtml(model.Button($"{item}/{action}", Markup.Humanize(action)));
		if (operations.Delete)
			_ = page.AppendHtml(model.Button($"{item}/delete", "Delete", "btn btn-danger"));
		return page.AppendHtml($"<a href=\"{Markup.Encode(path)}\">All</a></div></main>");
	}

	public static IHtmlContent Form<T>(FormModel<T> model) where T : class
	{
		var heading = model.Form.IsNew ? $"New {typeof(T).Name.ToLowerInvariant()}" : $"Edit {typeof(T).Name.ToLowerInvariant()}";
		var page = new HtmlContentBuilder().AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(heading)}</h1>").AppendHtml(
			Markup.OpenForm(model.Csrf, model.Form.Action, "form")
		);
		using var scope = new FormScope<T>(model.Form, () =>
		{ });
		return page
			.AppendHtml(scope.Fields())
			.AppendHtml(scope.Errors())
			.AppendHtml("<p>")
			.AppendHtml(scope.Submit(model.Form.IsNew ? "Create" : "Save"))
			.AppendHtml($" <a href=\"{Markup.Encode(model.Form.Cancel)}\">Cancel</a></p></form></main>");
	}

	public static IHtmlContent Problem(string title, IEnumerable<string> details, string back) =>
		new HtmlContentBuilder()
			.AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(title)}</h1>")
			.AppendHtml(Markup.Messages(details))
			.AppendHtml($"<p><a href=\"{Markup.Encode(back)}\">Back</a></p></main>");

	// used when the app has no Common/Layout.cshtml of its own
	public static IHtmlContent Layout(Page page) => new LayoutContent(page);

	private sealed class LayoutContent(Page page) : IHtmlContent
	{
		public void WriteTo(TextWriter writer, System.Text.Encodings.Web.HtmlEncoder encoder)
		{
			writer.Write("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
			writer.Write("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
			writer.Write($"<title>{Markup.Encode(page.Title)}</title></head><body>");
			var body = new StringWriter();
			page.Body.RenderAsync(body, encoder).AsTask().GetAwaiter().GetResult();
			writer.Write(body.ToString());
			writer.Write("</body></html>");
		}
	}
}
