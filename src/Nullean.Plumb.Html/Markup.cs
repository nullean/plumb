using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

// the elements the default pages and the form helpers write; every value that is not markup is encoded
internal static class Markup
{
	public static string Encode(string? value) => HtmlEncoder.Default.Encode(value ?? "");

	public static IHtmlContent OpenForm(
		CsrfToken csrf,
		string action,
		string css,
		Attributes? own = null,
		string? id = null,
		(string, string?)[]? htmx = null,
		bool files = false
	) =>
		new HtmlString(
			$"<form{Attributes.Write(own, [("class", css), ("id", id), ("method", "post"), ("action", action), ("enctype", files ? "multipart/form-data" : null), .. htmx ?? []])}>" +
				$"<input type=\"hidden\" name=\"{Encode(csrf.FieldName)}\" value=\"{Encode(csrf.Value)}\">"
		);

	// the version a form was filled from, so a change made meanwhile is not overwritten
	public static IHtmlContent Version(string? version) =>
		new HtmlString(version is null ? "" : $"<input type=\"hidden\" name=\"_version\" value=\"{Encode(version)}\">");

	public static IHtmlContent Submit(string text, string css, Attributes? own = null, string? id = null) =>
		new HtmlString($"<button{Attributes.Write(own, ("id", id), ("class", css), ("type", "submit"))}>{Encode(text)}</button>");

	// An id made from an address or a row's name. htmx keeps the focus through a swap only for an element that has an id, in what
	// it replaced and in what replaces it, so a button that swaps its own region has one.
	public static string Slug(string value) => string.Concat(value.Trim('/').Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-'));

	// what htmx reads goes on the form, which is what posts; the rest on the button
	public static IHtmlContent Button(
		CsrfToken csrf,
		string action,
		string text,
		string css,
		Attributes? own = null,
		string? region = null,
		string? at = null
	) =>
		new HtmlContentBuilder()
			.AppendHtml(OpenForm(csrf, action, "inline", own?.Where(htmx: true), htmx: region is null ? null : InPlace.Attributes(action, region, at)))
			.AppendHtml(Submit(text, css, own?.Where(htmx: false), region is null ? null : $"plumb-button-{Slug(action)}"))
			.AppendHtml("</form>");

	public static IHtmlContent Messages(IEnumerable<string> messages) =>
		new HtmlString(string.Concat(messages.Select(m => $"<p class=\"field-error\" role=\"alert\">{Encode(m)}</p>")));

	// with an id of its own, which is there with nothing to say too, so a live check can fill and empty it
	public static IHtmlContent Messages(IEnumerable<string> messages, string name, FormEnhancement? htmx) =>
		htmx is null ? Messages(messages) : Group($"{Id(name)}-errors", messages);

	public static IHtmlContent Group(string id, IEnumerable<string> messages) =>
		new HtmlContentBuilder().AppendHtml($"<div id=\"{Encode(id)}\" class=\"form-errors\">").AppendHtml(Messages(messages)).AppendHtml("</div>");

	// where messages go when htmx answers a button: always there, to be swapped out of band
	public static IHtmlContent NoticeArea(IHtmlContent content, bool outOfBand) =>
		new HtmlContentBuilder()
			.AppendHtml(
				// a polite region, so a screen reader reads what is put in it
				outOfBand ? "<div id=\"plumb-notices\" aria-live=\"polite\" hx-swap-oob=\"true\">" : "<div id=\"plumb-notices\" aria-live=\"polite\">"
			)
			.AppendHtml(content)
			.AppendHtml("</div>");

	public static IHtmlContent Refusals(IEnumerable<string> messages) =>
		// focusable and first to be focused, so a keyboard user lands on what was refused (htmx focuses what has autofocus in what it swaps in)
		new HtmlString(
			$"<div class=\"notices notices-error\" role=\"alert\" tabindex=\"-1\" autofocus>{string.Concat(messages.Select(m => $"<p>{Encode(m)}</p>"))}</div>"
		);

	public static IHtmlContent Notices(IReadOnlyList<string> messages) =>
		new HtmlString(messages.Count == 0 ? "" : $"<div class=\"notices\" role=\"status\">{string.Concat(messages.Select(m => $"<p>{Encode(m)}</p>"))}</div>");

	/// <summary><c>Lines.Sku</c> is <c>lines-sku</c>.</summary>
	public static string Id(string name) => name.ToLowerInvariant().Replace('.', '-').Replace('[', '-').Replace("]", "");

	// Enter in a text box presses a form's first submit button, which must not be one that removes a row
	public static IHtmlContent DefaultSubmit { get; } = new HtmlString("<button type=\"submit\" hidden tabindex=\"-1\"></button>");

	// says which rows the form holds; the empty one says the collection was on the form at all, so removing every row is not "not sent"
	public static IHtmlContent RowIndex(string list, string key) =>
		new HtmlString($"<input type=\"hidden\" name=\"{Encode(list)}.Index\" value=\"{Encode(key)}\">");

	public static IHtmlContent RemoveRow(string list, string key, FormEnhancement? htmx, string text = "Remove", Attributes? own = null) =>
		Row($"remove:{list}:{key}", text, htmx, own);

	public static IHtmlContent AddRow(string list, string label, FormEnhancement? htmx, Attributes? own = null) =>
		Row($"add:{list}", $"Add to {label.ToLowerInvariant()}", htmx, own);

	// a row of a variant list: what it was shown as, and what it is to be
	public static IHtmlContent RowKind(string row, string variant) =>
		new HtmlString($"<input type=\"hidden\" name=\"{Encode(row)}.{FormReader.KindField}\" value=\"{Encode(variant)}\">");

	public static IHtmlContent TypeSelect(string row, IEnumerable<(string Key, string Label)> variants, string selected) =>
		new HtmlString(
			$"<select name=\"{Encode(row)}.{FormReader.TypeField}\" aria-label=\"Type\">" + string.Concat(
				variants.Select(v => $"<option value=\"{Encode(v.Key)}\"{(v.Key == selected ? " selected" : "")}>{Encode(v.Label)}</option>")
			) + "</select>"
		);

	public static IHtmlContent ChangeType(string list, string key, FormEnhancement? htmx) => Row($"type:{list}:{key}", "Change type", htmx, null);

	public static IHtmlContent AddVariant(string list, string variant, string text, FormEnhancement? htmx, Attributes? own = null) =>
		Row($"add:{list}:{variant}", text, htmx, own);

	private static HtmlString Row(string value, string text, FormEnhancement? htmx, Attributes? own)
	{
		(string, string?)[] attributes =
		[
			("id", htmx is null ? null : $"{htmx.FormId}-{Slug(value)}"),
			("class", "btn"),
			("type", "submit"),
			("name", FormReader.RowField),
			("value", value),
			("formnovalidate", Attributes.Bare),
			.. htmx?.Rows ?? []
		];
		return new($"<button{Attributes.Write(own, attributes)}>{Encode(text)}</button>");
	}

	public static IHtmlContent Field(
		string name,
		string label,
		InputKind kind,
		bool required,
		string? value,
		IReadOnlyList<string>? options,
		IReadOnlyList<string>? messages,
		FieldRules? rules,
		IReadOnlyList<string>? chosen,
		bool mayBeBlank,
		Attributes? own = null,
		FormEnhancement? htmx = null,
		string? help = null,
		string? prompt = null,
		IReadOnlyList<Choice>? picks = null,
		string? search = null
	)
	{
		var id = Id(name);
		var described = help is { Length: > 0 } ? $"{id}-error {id}-help" : $"{id}-error";
		var hint = help is { Length: > 0 } ? $"<small id=\"{id}-help\" class=\"field-help\">{Encode(help)}</small>" : "";
		// datetime-local takes a clock time and nothing else
		if (kind == InputKind.DateTime && value is { Length: > 19 } && value[19] is '+' or '-')
			value = value[..19];
		if (kind is InputKind.Radio or InputKind.CheckboxGroup)
			return Choices(name, label, kind == InputKind.Radio, value, chosen, options ?? [], messages, own, htmx, help);
		var invalid = messages is { Count: > 0 };
		(string, string?)[] common =
		[
			("id", id),
			("name", name),
			("aria-invalid", invalid ? "true" : "false"),
			("aria-describedby", described),
			("aria-required", required ? "true" : null),
			.. htmx?.Check(name) ?? []
		];
		// a box that must be checked is not what [Required] says, and a row or group left blank is dropped rather than refused
		var insists = required && !mayBeBlank && kind is not (InputKind.Checkbox or InputKind.Range) && rules?.AllowsEmpty != true;
		(string, string?)[] enforced =
		[
			.. common,
			("required", insists ? Attributes.Bare : null),
			("minlength", Number(rules?.MinLength)),
			("maxlength", Number(rules?.MaxLength)),
			("min", rules?.Min),
			("max", rules?.Max),
			("pattern", rules?.Pattern),
			("placeholder", prompt is { Length: > 0 } &&
				kind is not (InputKind.Select or InputKind.Checkbox or InputKind.Range or InputKind.Date or InputKind.DateTime or InputKind.Time)
				? prompt
				: null)
		];
		var control = kind switch
		{
			InputKind.TextArea => $"<textarea{Attributes.Write(own, [.. enforced, ("rows", "5")])}>{Encode(value)}</textarea>",
			// a key the person picks by name: the blank is there so that nothing is chosen for them
			InputKind.Select when picks is not null && search is not null && htmx is not null =>
				// a box that narrows the select: what it finds replaces the options, and the choice the record has stays the first of them. It is outside the form's fields, so it posts nothing
				$"<input type=\"search\" name=\"q\" form=\"{Encode(id)}-search\" id=\"{Encode(id)}-search\" maxlength=\"100\" autocomplete=\"off\" enterkeyhint=\"search\" aria-label=\"{Encode(label)}\" " +
					$"hx-get=\"{Encode(search)}\" hx-trigger=\"input changed delay:250ms, search\" hx-target=\"#{Encode(id)}\" hx-swap=\"innerHTML\" hx-vals=\"{Encode($"{{\"keep\":\"{System.Text.Json.JsonEncodedText.Encode(value ?? "")}\"}}")}\">" +
					$"<select{Attributes.Write(own, enforced)}><option value=\"\"{(string.IsNullOrEmpty(value) ? " selected" : "")}></option>" + string.Concat(
					picks.Select(c => $"<option value=\"{Encode(c.Value)}\"{(c.Value == value ? " selected" : "")}>{Encode(c.Label)}</option>")
				) + "</select>",
			InputKind.Select when picks is not null =>
				$"<select{Attributes.Write(own, enforced)}><option value=\"\"{(string.IsNullOrEmpty(value) ? " selected" : "")}></option>" + string.Concat(
					picks.Select(c => $"<option value=\"{Encode(c.Value)}\"{(c.Value == value ? " selected" : "")}>{Encode(c.Label)}</option>")
				) + "</select>",
			InputKind.Select =>
				$"<select{Attributes.Write(own, enforced)}>" + string.Concat(
					(options ?? []).Select(o => $"<option value=\"{Encode(o)}\"{(o == value ? " selected" : "")}>{Encode(o)}</option>")
				) + "</select>",
			// the hidden "false" says the box was on the form, so an unchecked box is not mistaken for a field that was never sent
			InputKind.Checkbox =>
				$"<input type=\"hidden\" name=\"{Encode(name)}\" value=\"false\">" +
					$"<input{Attributes.Write(own, [("type", "checkbox"), .. common, ("value", "true"), ("checked", value == "true" ? Attributes.Bare : null)])}>",
			// neither what was typed nor what is stored is written back into a page
			// nothing writes it back, so a swap of the form leaves the element as it is
			// what is kept is not written back into a file input, which a browser would not take anyway: its name is shown beside it, and a new choice replaces it
			InputKind.File =>
				(string.IsNullOrEmpty(value) ? "" : $"<span class=\"current-file\">{Encode(value)}</span> ") +
					$"<input{Attributes.Write(own, [("type", "file"), .. common, ("required", insists && string.IsNullOrEmpty(value) ? Attributes.Bare : null)])}>",
			InputKind.Password =>
				$"<input{Attributes.Write(own, [("type", "password"), .. enforced, ("autocomplete", "new-password"), ("hx-preserve", htmx is null ? null : "true")])}>",
			_ =>
				$"<input{Attributes.Write(own, [("type", Type(kind)), ("step", Step(kind, rules)), ("inputmode", InputMode(kind, rules)), .. enforced, ("value", value ?? ""), ("autocomplete", Autocomplete(kind, name))])}>"
		};
		return new HtmlString(
			$"<p><label for=\"{id}\">{Encode(label)}</label>{control}{hint}" +
				$"<span id=\"{id}-error\" class=\"field-error\" role=\"alert\">{Encode(string.Join(" ", messages ?? []))}</span></p>"
		);
	}

	// radios or checkboxes in a fieldset, which names the group to a screen reader; each is labelled by the text beside it
	private static HtmlString Choices(
		string name,
		string label,
		bool one,
		string? value,
		IReadOnlyList<string>? chosen,
		IReadOnlyList<string> options,
		IReadOnlyList<string>? messages,
		Attributes? own,
		FormEnhancement? htmx,
		string? help
	)
	{
		var id = Id(name);
		var described = help is { Length: > 0 } ? $"{id}-error {id}-help" : $"{id}-error";
		var text = new List<string>
		{
			$"<fieldset{Attributes.Write(own, [("id", id), ("class", "choices"), ("aria-describedby", described)])}><legend>{Encode(label)}</legend>"
		};
		if (help is { Length: > 0 })
			text.Add($"<small id=\"{id}-help\" class=\"field-help\">{Encode(help)}</small>");
		// an unchecked box sends nothing, so this says the group was on the form: none checked is none chosen, not a field never sent
		if (!one)
			text.Add($"<input type=\"hidden\" name=\"{Encode(name)}\" value=\"\">");
		foreach (var option in options)
		{
			var on = one ? option == (value ?? "") : chosen?.Contains(option) == true;
			var input = Attributes.Write(
				null,
				[("type", one ? "radio" : "checkbox"), ("name", name), ("value", option), ("checked", on ? Attributes.Bare : null), .. htmx?.Check(name) ?? []]
			);
			text.Add($"<label><input{input}> {Encode(option.Length == 0 ? "(none)" : option)}</label>");
		}
		text.Add($"<span id=\"{id}-error\" class=\"field-error\" role=\"alert\">{Encode(string.Join(" ", messages ?? []))}</span></fieldset>");
		return new HtmlString(string.Concat(text));
	}

	// the keyboard a phone shows for a number: digits only for a whole one
	private static string? InputMode(InputKind kind, FieldRules? rules) => kind == InputKind.Number ? rules?.Whole == true ? "numeric" : "decimal" : null;

	// what a browser can fill in: from the kind where it says so, from the property's own name where it is a well-known one, otherwise nothing
	private static string Autocomplete(InputKind kind, string name)
	{
		if (kind == InputKind.Email)
			return "email";
		if (kind == InputKind.Url)
			return "url";
		var last = name[(name.LastIndexOf('.') + 1)..];
		return last.ToLowerInvariant() switch
		{
			"email" => "email",
			"firstname" or "givenname" => "given-name",
			"lastname" or "surname" or "familyname" => "family-name",
			"phone" or "telephone" or "tel" => "tel",
			"username" => "username",
			"street" or "streetaddress" => "street-address",
			"postalcode" or "zip" or "zipcode" or "postcode" => "postal-code",
			"city" => "address-level2",
			"country" => "country-name",
			"organization" or "organisation" or "company" => "organization",
			_ => "off"
		};
	}

	private static string? Number(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture);

	private static string? Step(InputKind kind, FieldRules? rules) => kind is InputKind.Number or InputKind.Range ? rules?.Whole == true ? "1" : "any" : null;

	private static string Type(InputKind kind) => kind switch
	{
		InputKind.Number => "number",
		InputKind.Range => "range",
		InputKind.Date => "date",
		InputKind.DateTime => "datetime-local",
		InputKind.Time => "time",
		InputKind.Email => "email",
		InputKind.Url => "url",
		_ => "text"
	};

	/// <summary><c>remove-archived</c> is <c>Remove archived</c>.</summary>
	public static string Humanize(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..].Replace('-', ' ');
}
