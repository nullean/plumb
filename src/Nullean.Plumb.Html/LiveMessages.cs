using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// What a live check answers: the message elements of the form as it would be shown, each swapped into its place out of band. They are
// taken from the page itself, so a page of your own is answered for the inputs it has.
internal static partial class LiveMessages
{
	// Plumb's own markup, with every text in it encoded
	[GeneratedRegex("<span id=\"([^\"]+)-error\" class=\"field-error\" role=\"alert\">([^<]*)</span>")]
	private static partial Regex Field();

	[GeneratedRegex("<div id=\"([^\"]+)-errors\" class=\"form-errors\">((?:<p class=\"field-error\" role=\"alert\">[^<]*</p>)*)</div>")]
	private static partial Regex Group();

	/// <summary>
	/// Only what has been touched speaks: the input that changed, those with something in them, and the groups around them. The
	/// messages of the form as a whole always do.
	/// </summary>
	public static string From(string page, string changed, IFormCollection posted, FormEnhancement htmx)
	{
		var touched = posted
			.Where(f => !f.Key.StartsWith('_') && !f.Key.EndsWith(".Index", StringComparison.Ordinal) && f.Value.Any(v => !string.IsNullOrEmpty(v)))
			.Select(f => Markup.Id(f.Key))
			.Append(Markup.Id(changed))
			.ToHashSet(StringComparer.Ordinal);
		var all = new StringBuilder();
		foreach (Match field in Field().Matches(page))
		{
			var id = field.Groups[1].Value;
			if (touched.Contains(id))
				_ = all
					.Append("<span id=\"")
					.Append(id)
					.Append("-error\" class=\"field-error\" role=\"alert\" hx-swap-oob=\"true\">")
					.Append(field.Groups[2].Value)
					.Append("</span>");
		}
		foreach (Match group in Group().Matches(page))
		{
			var id = group.Groups[1].Value;
			if (id == htmx.FormId || touched.Any(t => t == id || t.StartsWith(id + "-", StringComparison.Ordinal)))
				_ = all
					.Append("<div id=\"")
					.Append(id)
					.Append("-errors\" class=\"form-errors\" hx-swap-oob=\"true\">")
					.Append(group.Groups[2].Value)
					.Append("</div>");
		}
		return all.ToString();
	}
}
