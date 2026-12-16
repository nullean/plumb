using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// what a list page knows beyond its items: where it is, what was asked, and what htmx may do there
internal sealed record Listing(string Path, IReadOnlyList<QueryParameter> Query, IQueryCollection Asked, HtmxOptions? Htmx)
{
	public const string Results = "plumb-results";

	// a cursor is where a page starts, and a list of values with no choices to offer has no input to search by; the order, the page size
	// and the total are how the results are shown and not what they are, so a search keeps them hidden
	private static readonly string[] Shown = ["sort", "limit", "total"];

	private IEnumerable<QueryParameter> Searched =>
		Query.Where(
			p => !p.Name.Equals("cursor", StringComparison.OrdinalIgnoreCase) && !Shown.Contains(p.Name, StringComparer.OrdinalIgnoreCase) &&
				(p.ValueType != typeof(string[]) || p.Options is not null)
		);

	public bool Searchable => Searched.Any();

	public IHtmlContent Search(string region, string text, Attributes? own)
	{
		if (!Searchable)
			return HtmlString.Empty;
		(string, string?)[] htmx = Htmx is null
			? []
			: [
				("hx-get", Path),
				("hx-target", "#" + region),
				("hx-select", "#" + region),
				("hx-swap", "outerHTML"),
				("hx-push-url", "true"),
				("hx-trigger", "input delay:300ms, submit"),
				("hx-sync", "this:replace"),
				.. InPlace.Header
			];
		var form = new HtmlContentBuilder().AppendHtml(
			$"<form{Attributes.Write(own, [("class", "search"), ("method", "get"), ("action", Path), ("role", "search"), .. htmx])}>"
		);
		foreach (var parameter in Searched)
			_ = form.AppendHtml(Input(parameter));
		foreach (var parameter in Query.Where(p => Shown.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && Asked[p.Name].ToString().Length > 0))
			_ = form.AppendHtml(
				$"<input type=\"hidden\" name=\"{Markup.Encode(parameter.Name)}\" value=\"{Markup.Encode(Asked[parameter.Name].ToString())}\">"
			);
		return form.AppendHtml($"<button class=\"btn\" type=\"submit\">{Markup.Encode(text)}</button></form>");
	}

	private HtmlString Input(QueryParameter parameter)
	{
		var name = Markup.Encode(parameter.Name);
		var id = "search-" + Markup.Id(parameter.Name);
		var value = Asked[parameter.Name].ToString();
		var type = parameter.ValueType;
		if (parameter.Multiple && parameter.Options is { } many)
			return Boxes(parameter.Name, many);
		var control = parameter.Options is { } options
			? $"<select id=\"{id}\" name=\"{name}\"><option value=\"\"></option>" + string.Concat(
				options.Select(
					o =>
						$"<option value=\"{Markup.Encode(o)}\"{(o.Equals(value, StringComparison.OrdinalIgnoreCase) ? " selected" : "")}>{Markup.Encode(o)}</option>"
				)
			) + "</select>"
			: type == typeof(bool)
				? $"<input type=\"checkbox\" id=\"{id}\" name=\"{name}\" value=\"true\"{(value.Contains("true", StringComparison.Ordinal) ? " checked" : "")}>"
				: $"<input type=\"{Type(type)}\" id=\"{id}\" name=\"{name}\" value=\"{Markup.Encode(value)}\">";
		return new HtmlString($"<label for=\"{id}\">{Markup.Encode(Markup.Humanize(parameter.Name))}</label>{control}");
	}

	// a group of boxes, and the ones that were asked for checked; a value may be several names joined by commas
	private HtmlString Boxes(string name, IReadOnlyList<string> options)
	{
		var asked = Asked[name].SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
		var boxes = string.Concat(
			options.Select(
				o => $"<label><input type=\"checkbox\" name=\"{Markup.Encode(name)}\" value=\"{Markup.Encode(o)}\"" +
					$"{(asked.Contains(o, StringComparer.OrdinalIgnoreCase) ? " checked" : "")}> {Markup.Encode(o)}</label>"
			)
		);
		return new HtmlString($"<fieldset class=\"choices\"><legend>{Markup.Encode(Markup.Humanize(name))}</legend>{boxes}</fieldset>");
	}

	private static string Type(Type type) =>
		type == typeof(string)
			? "search"
			: type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(decimal) || type == typeof(double) || type == typeof(float)
				? "number"
				: type == typeof(DateOnly) ? "date" : type == typeof(DateTime) ? "datetime-local" : type == typeof(TimeOnly) ? "time" : "text";

	// the link to the next page, which htmx swaps for that page's items and its own next link
	public IHtmlContent More(string next, string items, int columns, string text)
	{
		var element = items[(items.LastIndexOfAny([' ', '>']) + 1)..];
		var (open, close) = element switch
		{
			"tr" => ($"<tr data-plumb-more><td colspan=\"{columns.ToString(System.Globalization.CultureInfo.InvariantCulture)}\">", "</td></tr>"),
			"li" => ("<li data-plumb-more>", "</li>"),
			_ => ("<div data-plumb-more>", "</div>")
		};
		(string, string?)[] htmx = Htmx is null
			? []
			: [
				("hx-get", next),
				("hx-target", "closest [data-plumb-more]"),
				("hx-select", $"#{Results} {items}"),
				("hx-swap", "outerHTML"),
				("hx-trigger", Htmx.InfiniteScroll ? "revealed, click" : null)
			];
		return new HtmlString($"{open}<a{Attributes.Write(null, [("href", next), ("rel", "next"), .. htmx])}>{Markup.Encode(text)}</a>{close}");
	}
}
