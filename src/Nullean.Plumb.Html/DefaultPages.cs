using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

// what a type gets before anyone writes a .cshtml: a fragment, like every page, so the app's layout wraps it
internal static partial class DefaultPages
{
	public static IHtmlContent List<T>(EntityView<T> view, ListModel<T> model, ModuleOperations operations, string path, Func<T, string?> link) where T : class
	{
		var page = new HtmlContentBuilder().AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(Texts.T(view.Title))}</h1>");
		if (operations.Create)
			_ = page.AppendHtml($"<p><a class=\"btn\" href=\"{Markup.Encode(path)}/new\">{Markup.Encode(Texts.T("New"))}</a></p>");
		if (operations.Import)
			_ = page.AppendHtml(Markup.OpenForm(model.Csrf, $"{path}/import", "inline", files: true)).AppendHtml(
				$"<input type=\"file\" name=\"file\" accept=\".csv,.ndjson,.jsonl,text/csv\" required aria-label=\"{Markup.Encode(Texts.T("File to import"))}\"> <button type=\"submit\">{Markup.Encode(Texts.T("Import"))}</button></form>"
			);
		foreach (var action in operations.CollectionActions)
			_ = page.AppendHtml(model.Button($"{path}/{action}", Texts.T(Markup.Humanize(action))));

		// without EnhanceWithHtmx() the page is what it always was
		var htmx = model.Listing is { Htmx: not null } listing ? listing : null;
		if (htmx is not null)
			_ = page.AppendHtml(model.Search()).AppendHtml($"<div id=\"{Listing.Results}\">");
		var end = htmx is null ? "</main>" : "</div></main>";

		if (model.Items.Count == 0)
			return page
				.AppendHtml($"<p class=\"empty\">{Markup.Encode(Texts.T("Nothing here yet."))}</p>")
				.AppendHtml(NextPage(model.NextPage))
				.AppendHtml(end);

		var columns = view.Fields.Where(f => f.Nested is null && f.Kind != InputKind.Password).Take(4).ToArray();
		var bulk = operations.BulkActions.Count > 0 && view.Id is not null;
		var menu = model.Rows.Count == model.Items.Count && model.Rows.Any(r => r.Update || r.Delete || r.ItemActions.Count > 0);
		_ = page.AppendHtml("<table><thead><tr>");
		if (bulk)
			_ = page.AppendHtml($"<th><span class=\"visually-hidden\">{Markup.Encode(Texts.T("Select"))}</span></th>");
		foreach (var column in columns)
			_ = page.AppendHtml(model.Header(column.Name, Texts.T(column.Label)));
		if (menu)
			_ = page.AppendHtml($"<th><span class=\"visually-hidden\">{Markup.Encode(Texts.T("Actions"))}</span></th>");
		_ = page.AppendHtml("</tr></thead><tbody>");
		var row = 0;
		foreach (var item in model.Items)
		{
			_ = page.AppendHtml("<tr>");
			if (bulk)
				_ = page.AppendHtml(
					$"<td><input type=\"checkbox\" name=\"id\" value=\"{Markup.Encode(view.Id!(item))}\" form=\"plumb-bulk\" aria-label=\"{Markup.Encode(Texts.T("Select"))}\"></td>"
				);
			for (var i = 0; i < columns.Length; i++)
			{
				var text = Timed(columns[i], item, Markup.Encode(FieldRendering.Display(columns[i], item)));
				// the first column is the way in to the item
				var cell = i == 0 && link(item) is { } href
					? $"<a href=\"{Markup.Encode(href)}\">{(text.Length == 0 ? "(untitled)" : text)}</a>"
					: Linked(text, FieldRendering.Link(columns[i], item));
				_ = page.AppendHtml($"<td>{cell}</td>");
			}
			if (menu)
				_ = page.AppendHtml(RowMenu(model, model.Rows[row], link(item), row));
			row++;
			_ = page.AppendHtml("</tr>");
		}
		if (htmx is not null)
			return page
				.AppendHtml(model.More(columns: columns.Length))
				.AppendHtml("</tbody></table>")
				.AppendHtml(BulkForm(model, operations, path, bulk))
				.AppendHtml(model.Pager())
				.AppendHtml(end);
		// a numbered pager has its own way forward
		return page
			.AppendHtml("</tbody></table>")
			.AppendHtml(BulkForm(model, operations, path, bulk))
			.AppendHtml(model.Listing is { Numbered: true } ? HtmlString.Empty : NextPage(model.NextPage))
			.AppendHtml(model.Pager())
			.AppendHtml(end);
	}

	// what the user may do with one item, in a popover the button opens: Escape, light dismiss and focus come from the platform, and a browser
	// without popovers shows it in the cell, which still works
	private static IHtmlContent RowMenu<T>(ListModel<T> model, ModuleOperations row, string? item, int index) where T : class
	{
		if (item is null || (!row.Update && !row.Delete && row.ItemActions.Count == 0))
			return new HtmlString("<td></td>");
		var id = $"plumb-row-{index}";
		var cell = new HtmlContentBuilder().AppendHtml(
			$"<td><button type=\"button\" class=\"btn\" popovertarget=\"{id}\" aria-label=\"{Markup.Encode(Texts.T("Actions"))}\">&#8943;</button>"
		).AppendHtml($"<div id=\"{id}\" popover class=\"menu\"><ul>");
		if (row.Update)
			_ = cell.AppendHtml($"<li><a href=\"{Markup.Encode(item)}/edit\">{Markup.Encode(Texts.T("Edit"))}</a></li>");
		foreach (var action in row.ItemActions)
			_ = cell
				.AppendHtml("<li>")
				.AppendHtml(model.Button($"{item}/{action}", Texts.T(Markup.Humanize(action)), "btn-link", region: "main"))
				.AppendHtml("</li>");
		// the confirmation is a page of its own, so a delete is never one click away from a list
		if (row.Delete)
			_ = cell.AppendHtml($"<li><a href=\"{Markup.Encode(item)}/delete\">{Markup.Encode(Texts.T("Delete"))}</a></li>");
		return cell.AppendHtml("</ul></div></td>");
	}

	// the rows' checkboxes name this form, and each button posts the chosen ids to its action
	private static IHtmlContent BulkForm<T>(ListModel<T> model, ModuleOperations operations, string path, bool bulk) where T : class
	{
		if (!bulk)
			return HtmlString.Empty;
		var form = new HtmlContentBuilder().AppendHtml(Markup.OpenForm(model.Csrf, $"{path}/bulk/{operations.BulkActions[0]}", "inline", id: "plumb-bulk"));
		foreach (var action in operations.BulkActions)
			_ = form.AppendHtml(
				$"<button type=\"submit\" class=\"btn\" formaction=\"{Markup.Encode(path)}/bulk/{Markup.Encode(action)}\">{Markup.Encode(Texts.T("{0} selected", Texts.T(Markup.Humanize(action))))}</button> "
			);
		return form.AppendHtml("</form>");
	}

	// text is already encoded; an empty one is not a link to nothing
	// a date or a time is a <time>, so a reader, a crawler or a script has it in a form that is not the text's locale; only a value the element's datetime may hold
	private static string Timed<T>(FieldInfo<T> field, T item, string text)
	{
		if (
			text.Length == 0 || field.Kind is not (InputKind.Date or InputKind.DateTime or InputKind.Time) || field.Value(item) is not { } value ||
			!MachineTime().IsMatch(value)
		)
			return text;
		return $"<time datetime=\"{value}\">{text}</time>";
	}

	// 2026-01-02, 2026-01-02T10:30[:45[.123]][Z|+01:00], 10:30[:45[.123]]: what HTML takes as a date, a local or global date and time, and a time
	[GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?(Z|[+-]\d{2}:\d{2})?)?|\d{2}:\d{2}(:\d{2}(\.\d{1,3})?)?)$")]
	private static partial Regex MachineTime();

	private static string Linked(string text, string? url) => url is null || text.Length == 0 ? text : $"<a href=\"{Markup.Encode(url)}\">{text}</a>";

	private static HtmlString NextPage(string? link) => new(link is null ? "" : $"<p><a href=\"{Markup.Encode(link)}\" rel=\"next\">Next</a></p>");

	public static IHtmlContent Show<T>(
		EntityView<T> view,
		ShowModel<T> model,
		ModuleOperations operations,
		string path,
		Func<T, string?> link,
		string? version = null
	) where T : class
	{
		var item = link(model.Item) ?? path;
		var page = new HtmlContentBuilder().AppendHtml(
			$"<main id=\"main\"><h1>{Markup.Encode(view.Fields.FirstOrDefault(f => f.Nested is null && f.Kind != InputKind.Password)?.Value(model.Item) ?? view.Title)}</h1><dl>"
		);
		foreach (var field in view.Fields.Where(f => f.Kind != InputKind.Password))
			_ = page.AppendHtml(
				$"<dt>{Markup.Encode(Texts.T(field.Label))}</dt><dd>{Linked(Timed(field, model.Item, Markup.Encode(FieldRendering.Display(field, model.Item))), FieldRendering.Link(field, model.Item))}</dd>"
			);
		_ = page.AppendHtml("</dl><div class=\"actions\">");
		if (operations.Update)
			_ = page.AppendHtml($"<a class=\"btn\" href=\"{Markup.Encode(item)}/edit\">{Markup.Encode(Texts.T("Edit"))}</a>");
		foreach (var action in operations.ItemActions)
			_ = page.AppendHtml(model.Button($"{item}/{action}", Texts.T(Markup.Humanize(action)), region: "main"));
		if (operations.Delete)
		{
			// a popover the button opens, with the platform's Escape, light dismiss and focus return and no script; a browser without popovers
			// shows the same block in the page, which still deletes
			var name = view.Fields.FirstOrDefault(f => f.Nested is null && f.Kind != InputKind.Password)?.Value(model.Item) is { Length: > 0 } first
				? first
				: view.Title;
			_ = page
				.AppendHtml($"<button type=\"button\" class=\"btn btn-danger\" popovertarget=\"plumb-delete\">{Markup.Encode(Texts.T("Delete"))}</button>")
				.AppendHtml(
					$"<div id=\"plumb-delete\" popover role=\"alertdialog\" aria-labelledby=\"plumb-delete-title\"><h2 id=\"plumb-delete-title\">{Markup.Encode(Texts.T("Delete {0}?", name))}</h2><p>{Markup.Encode(Texts.T("This cannot be undone."))}</p><div class=\"actions\">"
				)
				.AppendHtml(Markup.OpenForm(model.Csrf, $"{item}/delete", "inline"))
				.AppendHtml(Markup.Version(version))
				.AppendHtml(Markup.Submit(Texts.T("Delete"), "btn btn-danger"))
				.AppendHtml(
					$"</form><button type=\"button\" class=\"btn\" popovertarget=\"plumb-delete\" popovertargetaction=\"hide\">{Markup.Encode(Texts.T("Cancel"))}</button></div></div>"
				);
		}
		_ = page.AppendHtml($"<a href=\"{Markup.Encode(path)}\">{Markup.Encode(Texts.T("All"))}</a></div>");
		foreach (var upload in operations.Uploads)
		{
			// the token is the form's first field, which is where an upload looks for it: the body is never read whole to find it
			var label = Texts.T(Markup.Humanize(upload));
			_ = page
				.AppendHtml($"<form class=\"upload\" method=\"post\" enctype=\"multipart/form-data\" action=\"{Markup.Encode($"{item}/{upload}")}\">")
				.AppendHtml($"<input type=\"hidden\" name=\"{Markup.Encode(model.Csrf.FieldName)}\" value=\"{Markup.Encode(model.Csrf.Value)}\">")
				.AppendHtml($"<label>{Markup.Encode(label)} <input type=\"file\" name=\"file\" required></label> ")
				.AppendHtml(Markup.Submit(label, "btn"))
				.AppendHtml("</form>");
		}
		return page.AppendHtml("</main>");
	}

	public static IHtmlContent Form<T>(FormModel<T> model, FormEnhancement? htmx) where T : class
	{
		var heading = Texts.T(model.Form.IsNew ? "New {0}" : "Edit {0}", typeof(T).Name.ToLowerInvariant());
		var page = new HtmlContentBuilder().AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(heading)}</h1>").AppendHtml(
			Markup.OpenForm(model.Csrf, model.Form.Action, "form", id: htmx?.FormId, files: model.Form.Fields.Any(f => f.Kind == InputKind.File))
		);
		using var scope = new FormScope<T>(
			model.Form,
			static _ =>
			{ },
			static () =>
			{ },
			htmx
		);
		return page
			.AppendHtml(Markup.DefaultSubmit)
			.AppendHtml(Markup.Version(model.Form.Target.Version))
			.AppendHtml(scope.Fields())
			.AppendHtml(scope.Errors())
			.AppendHtml("<p>")
			.AppendHtml(scope.Submit(Texts.T(model.Form.IsNew ? "Create" : "Save")))
			.AppendHtml($" <a href=\"{Markup.Encode(model.Form.Cancel)}\">{Markup.Encode(Texts.T("Cancel"))}</a></p></form></main>");
	}

	public static IHtmlContent Confirm(string name, FormTarget target, CsrfToken csrf) =>
		new HtmlContentBuilder()
			.AppendHtml(
				$"<main id=\"main\"><h1>{Markup.Encode(Texts.T("Delete {0}?", name))}</h1><p>{Markup.Encode(Texts.T("This cannot be undone."))}</p><div class=\"actions\">"
			)
			.AppendHtml(Markup.OpenForm(csrf, target.Action, "inline"))
			.AppendHtml(Markup.Version(target.Version))
			.AppendHtml(Markup.Submit(Texts.T("Delete"), "btn btn-danger"))
			.AppendHtml("</form>")
			.AppendHtml($"<a href=\"{Markup.Encode(target.Cancel)}\">{Markup.Encode(Texts.T("Cancel"))}</a></div></main>");

	public static IHtmlContent Problem(string title, IEnumerable<string> details, string back) =>
		new HtmlContentBuilder()
			.AppendHtml($"<main id=\"main\"><h1>{Markup.Encode(Texts.T(title))}</h1>")
			.AppendHtml(Markup.Messages(details))
			.AppendHtml($"<p><a href=\"{Markup.Encode(back)}\">{Markup.Encode(Texts.T("Back"))}</a></p></main>");
}
