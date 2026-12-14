using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

// the elements the default pages and the form helpers write; every value that is not markup is encoded
internal static class Markup
{
	public static string Encode(string? value) => HtmlEncoder.Default.Encode(value ?? "");

	public static IHtmlContent OpenForm(CsrfToken csrf, string action, string css) =>
		new HtmlString(
			$"<form class=\"{Encode(css)}\" method=\"post\" action=\"{Encode(action)}\">" +
				$"<input type=\"hidden\" name=\"{Encode(csrf.FieldName)}\" value=\"{Encode(csrf.Value)}\">"
		);

	// the version a form was filled from, so a change made meanwhile is not overwritten
	public static IHtmlContent Version(string? version) =>
		new HtmlString(version is null ? "" : $"<input type=\"hidden\" name=\"_version\" value=\"{Encode(version)}\">");

	public static IHtmlContent Submit(string text, string css) => new HtmlString($"<button class=\"{Encode(css)}\" type=\"submit\">{Encode(text)}</button>");

	public static IHtmlContent Button(CsrfToken csrf, string action, string text, string css) =>
		new HtmlContentBuilder().AppendHtml(OpenForm(csrf, action, "inline")).AppendHtml(Submit(text, css)).AppendHtml("</form>");

	public static IHtmlContent Messages(IEnumerable<string> messages) =>
		new HtmlString(string.Concat(messages.Select(m => $"<p class=\"field-error\" role=\"alert\">{Encode(m)}</p>")));

	public static IHtmlContent Notices(IReadOnlyList<string> messages) =>
		new HtmlString(messages.Count == 0 ? "" : $"<div class=\"notices\" role=\"status\">{string.Concat(messages.Select(m => $"<p>{Encode(m)}</p>"))}</div>");

	/// <summary><c>Lines.Sku</c> is <c>lines-sku</c>.</summary>
	public static string Id(string name) => name.ToLowerInvariant().Replace('.', '-').Replace('[', '-').Replace("]", "");

	// Enter in a text box presses a form's first submit button, which must not be one that removes a row
	public static IHtmlContent DefaultSubmit { get; } = new HtmlString("<button type=\"submit\" hidden tabindex=\"-1\"></button>");

	// says which rows the form holds; the empty one says the collection was on the form at all, so removing every row is not "not sent"
	public static IHtmlContent RowIndex(string list, string key) =>
		new HtmlString($"<input type=\"hidden\" name=\"{Encode(list)}.Index\" value=\"{Encode(key)}\">");

	public static IHtmlContent RemoveRow(string list, string key, string text = "Remove") => Row($"remove:{list}:{key}", text);

	public static IHtmlContent AddRow(string list, string label) => Row($"add:{list}", $"Add to {label.ToLowerInvariant()}");

	// a row of a variant list: what it was shown as, and what it is to be
	public static IHtmlContent RowKind(string row, string variant) =>
		new HtmlString($"<input type=\"hidden\" name=\"{Encode(row)}.{FormReader.KindField}\" value=\"{Encode(variant)}\">");

	public static IHtmlContent TypeSelect(string row, IEnumerable<(string Key, string Label)> variants, string selected) =>
		new HtmlString(
			$"<select name=\"{Encode(row)}.{FormReader.TypeField}\" aria-label=\"Type\">" + string.Concat(
				variants.Select(v => $"<option value=\"{Encode(v.Key)}\"{(v.Key == selected ? " selected" : "")}>{Encode(v.Label)}</option>")
			) + "</select>"
		);

	public static IHtmlContent ChangeType(string list, string key) => Row($"type:{list}:{key}", "Change type");

	public static IHtmlContent AddVariant(string list, string variant, string text) => Row($"add:{list}:{variant}", text);

	private static HtmlString Row(string value, string text) =>
		new($"<button class=\"btn\" type=\"submit\" name=\"{FormReader.RowField}\" value=\"{Encode(value)}\" formnovalidate>{Encode(text)}</button>");

	public static IHtmlContent Field(
		string name,
		string label,
		InputKind kind,
		bool required,
		string? value,
		IReadOnlyList<string>? options,
		IReadOnlyList<string>? messages,
		FieldRules? rules,
		bool mayBeBlank
	)
	{
		var id = Id(name);
		// datetime-local takes a clock time and nothing else
		if (kind == InputKind.DateTime && value is { Length: > 19 } && value[19] is '+' or '-')
			value = value[..19];
		var invalid = messages is { Count: > 0 };
		var common = $"id=\"{id}\" name=\"{Encode(name)}\" aria-invalid=\"{(invalid ? "true" : "false")}\" aria-describedby=\"{id}-error\"" +
			(required ? " aria-required=\"true\"" : "");
		// a box that must be checked is not what [Required] says, and a row or group left blank is dropped rather than refused
		var enforced = common +
			(required && !mayBeBlank && kind is not (InputKind.Checkbox or InputKind.Range) && rules?.AllowsEmpty != true ? " required" : "") + Attributes(
			rules
		);
		var control = kind switch
		{
			InputKind.TextArea => $"<textarea {enforced} rows=\"5\">{Encode(value)}</textarea>",
			InputKind.Select =>
				$"<select {enforced}>" + string.Concat(
					(options ?? []).Select(o => $"<option value=\"{Encode(o)}\"{(o == value ? " selected" : "")}>{Encode(o)}</option>")
				) + "</select>",
			// the hidden "false" says the box was on the form, so an unchecked box is not mistaken for a field that was never sent
			InputKind.Checkbox =>
				$"<input type=\"hidden\" name=\"{Encode(name)}\" value=\"false\">" +
					$"<input type=\"checkbox\" {common} value=\"true\"{(value == "true" ? " checked" : "")}>",
			// neither what was typed nor what is stored is written back into a page
			InputKind.Password => $"<input type=\"password\" {enforced} autocomplete=\"new-password\">",
			_ => $"<input type=\"{Type(kind, rules)}\" {enforced} value=\"{Encode(value)}\" autocomplete=\"off\">"
		};
		return new HtmlString(
			$"<p><label for=\"{id}\">{Encode(label)}</label>{control}" +
				$"<span id=\"{id}-error\" class=\"field-error\" role=\"alert\">{Encode(string.Join(" ", messages ?? []))}</span></p>"
		);
	}

	private static string Attributes(FieldRules? rules) =>
		rules is null
			? ""
			: (rules.MinLength is { } shortest ? $" minlength=\"{shortest}\"" : "") + (rules.MaxLength is { } longest ? $" maxlength=\"{longest}\"" : "") +
				(rules.Min is { } min ? $" min=\"{Encode(min)}\"" : "") + (rules.Max is { } max ? $" max=\"{Encode(max)}\"" : "") +
				(rules.Pattern is { } pattern ? $" pattern=\"{Encode(pattern)}\"" : "");

	private static string Type(InputKind kind, FieldRules? rules) => kind switch
	{
		InputKind.Number => rules?.Whole == true ? "number\" step=\"1" : "number\" step=\"any",
		InputKind.Range => rules?.Whole == true ? "range\" step=\"1" : "range\" step=\"any",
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
