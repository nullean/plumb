using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// what a list page knows beyond its items: where it is, what was asked, and what htmx may do there
internal sealed record Listing(string Path, IReadOnlyList<QueryParameter> Query, IQueryCollection Asked, HtmxOptions? Htmx)
{
	public const string Results = "plumb-results";

	// the hidden fields of the search form, which a swap of the results replaces too, so a later search keeps the order the page was sorted in
	private const string Hidden = "plumb-shown";

	/// <summary>The items matching in all, when the service counted.</summary>
	public long? Total { get; init; }

	/// <summary>The cursor of the page before, when the service knows it.</summary>
	public string? Previous { get; init; }

	/// <summary>How to reach a numbered page, when the service can.</summary>
	public PageJump? Jump { get; init; }

	/// <summary>A numbered pager replaces "Load more": its pages swap the results and a page is no longer a continuation.</summary>
	public bool Numbered => Jump is { Size: > 0 } && Total is > 0;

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
		_ = form.AppendHtml($"<span id=\"{Hidden}\">");
		foreach (var parameter in Query.Where(p => Shown.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && Asked[p.Name].ToString().Length > 0))
			_ = form.AppendHtml(
				$"<input type=\"hidden\" name=\"{Markup.Encode(parameter.Name)}\" value=\"{Markup.Encode(Asked[parameter.Name].ToString())}\">"
			);
		_ = form.AppendHtml("</span>");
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
				: $"<input type=\"{Type(type)}\" id=\"{id}\" name=\"{name}\" value=\"{Markup.Encode(value)}\"{(type == typeof(string) ? " enterkeyhint=\"search\"" : "")}>";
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

	private QueryParameter? Sortable => Query.FirstOrDefault(p => p.Name.Equals("sort", StringComparison.OrdinalIgnoreCase) && p.Options is not null);

	// this page's address with one parameter replaced, and the cursor dropped unless it is the one replaced: another order starts on the first page
	private string Href(string name, string? value)
	{
		var query = Asked.Where(
			q => !q.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && !q.Key.Equals("cursor", StringComparison.OrdinalIgnoreCase)
		).SelectMany(q => q.Value, (q, v) => new KeyValuePair<string, string?>(q.Key, v));
		if (!string.IsNullOrEmpty(value))
			query = query.Append(new(name, value));
		return Path + QueryString.Create(query).ToUriComponent();
	}

	// a link that swaps the results in place, as the search does, when the page is enhanced
	private string Link(string href, string text, params ReadOnlySpan<(string Name, string? Value)> more)
	{
		(string, string?)[] htmx = Htmx is null
			? []
			: [
				("hx-get", href),
				("hx-target", "#" + Results),
				("hx-select", "#" + Results),
				("hx-swap", "outerHTML"),
				("hx-push-url", "true"),
				("hx-select-oob", Searchable ? "#" + Hidden : null),
				.. InPlace.Header
			];
		return $"<a{Attributes.Write(null, [("href", href), .. more, .. htmx])}>{text}</a>";
	}

	/// <summary>
	/// A column header. When <paramref name="field"/> is one of the names the list sorts by it is a link to the same list ordered by it, the other
	/// way round when it is the order now, and the cell says so in <c>aria-sort</c>.
	/// </summary>
	public IHtmlContent Header(string field, string label)
	{
		var text = Markup.Encode(label);
		var name = Sortable?.Options?.FirstOrDefault(o => o.Equals(field, StringComparison.OrdinalIgnoreCase));
		if (name is null)
			return new HtmlString($"<th scope=\"col\">{text}</th>");
		// the first field is the one that counts; the rest only break its ties
		var first = Asked["sort"].ToString().Split(',')[0].Trim();
		var current = first.TrimStart('-', '+').Equals(name, StringComparison.OrdinalIgnoreCase);
		var ascending = current && !first.StartsWith('-');
		var link = Link(
			Href("sort", ascending ? "-" + name : name),
			text + (current ? $"<span aria-hidden=\"true\"> {(ascending ? "&#9650;" : "&#9660;")}</span>" : ""),
			("class", "sort")
		);
		return new HtmlString($"<th scope=\"col\"{(current ? $" aria-sort=\"{(ascending ? "ascending" : "descending")}\"" : "")}>{link}</th>");
	}

	/// <summary>
	/// What the service counted and the pages to go to. Numbered pages need <see cref="Paged{T}.Jump"/>; without it there is the total and a link back
	/// to the page before, when the service gave one, and "Load more" goes on the way forward. Nothing when the service neither counted nor linked.
	/// </summary>
	public IHtmlContent Pager()
	{
		if (Total is null && Previous is null)
			return HtmlString.Empty;
		var nav = new HtmlContentBuilder().AppendHtml("<nav class=\"pager\" aria-label=\"Pages\">");
		if (Total is { } total)
			_ = nav.AppendHtml($"<span class=\"total\">{total.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} in all</span>");
		if (Numbered)
		{
			var (current, size, cursor) = Jump!;
			var last = (int)Math.Min(int.MaxValue, (Total!.Value + size - 1) / size);

			string Page(int n) => Href("cursor", cursor(n));

			if (current > 1)
				_ = nav.AppendHtml(Link(Page(current - 1), "Previous", ("rel", "prev")));
			// the first and last page and the ones around this, with a gap where the rest are
			var previousPage = 0;
			foreach (var n in new[] { 1, current - 2, current - 1, current, current + 1, current + 2, last }.Where(n => n >= 1 && n <= last).Distinct().Order())
			{
				if (n - previousPage > 1)
					_ = nav.AppendHtml("<span aria-hidden=\"true\">&hellip;</span>");
				var number = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
				_ = nav.AppendHtml(n == current ? $"<span aria-current=\"page\">{number}</span>" : Link(Page(n), number));
				previousPage = n;
			}
			if (current < last)
				_ = nav.AppendHtml(Link(Page(current + 1), "Next", ("rel", "next")));
		}
		else if (Previous is not null)
			_ = nav.AppendHtml(Link(Href("cursor", Previous), "Previous", ("rel", "prev")));
		return nav.AppendHtml("</nav>");
	}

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
