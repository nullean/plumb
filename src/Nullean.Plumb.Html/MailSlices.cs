using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>A mail written as a Razor slice: HTML for the clients that show it and, from the same slice, the text for those that do not.</summary>
public static partial class MailSlices
{
	/// <summary>
	/// Renders <paramref name="html"/> into a <see cref="Mail"/>. Without <paramref name="text"/> the text is the HTML's own, with links as <c>words (address)</c>
	/// and paragraphs and rows as lines; pass a slice of its own when that is not what the text should say. Pass <paramref name="context"/> when the slice reads the request;
	/// mail sent from a job has none, and a slice then must not.
	/// </summary>
	public static async ValueTask<Mail> ComposeAsync(
		this RazorSlice html,
		string to,
		string subject,
		RazorSlice? text = null,
		HttpContext? context = null,
		CancellationToken cancellation = default
	)
	{
		var markup = await Render(html, context, cancellation).ConfigureAwait(false);
		var plain = text is null ? TextOf(markup) : await Render(text, context, cancellation).ConfigureAwait(false);
		return new Mail(to, subject, plain, markup);
	}

	private static async ValueTask<string> Render(RazorSlice slice, HttpContext? context, CancellationToken cancellation)
	{
		if (context is not null)
			slice.HttpContext = context;
		using var writer = new StringWriter(CultureInfo.InvariantCulture);
		await slice.RenderAsync(writer, cancellationToken: cancellation).ConfigureAwait(false);
		return writer.ToString();
	}

	/// <summary>What a text-only client should see of some HTML.</summary>
	public static string TextOf(string html)
	{
		var text = Hidden().Replace(html, "");
		text = Anchor().Replace(text, m => Linked(m.Groups[1].Value, m.Groups[2].Value));
		text = Paragraph().Replace(text, "\n\n");
		text = Breaking().Replace(text, "\n");
		text = Tag().Replace(text, "");
		text = WebUtility.HtmlDecode(text).Replace("\r", "", StringComparison.Ordinal);
		text = Spaces().Replace(text, " ");
		text = Edges().Replace(text, "\n");
		text = Blank().Replace(text, "\n\n");
		return text.Trim() + "\n";
	}

	// a link says where it goes, unless the words already are the address
	private static string Linked(string href, string inner)
	{
		var words = WebUtility.HtmlDecode(Tag().Replace(inner, "")).Trim();
		var address = WebUtility.HtmlDecode(href).Trim();
		return words.Length == 0 || words == address ? address : $"{words} ({address})";
	}

	[GeneratedRegex(@"<(style|script|head)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
	private static partial Regex Hidden();

	[GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*""([^""]*)""[^>]*>(.*?)</a\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
	private static partial Regex Anchor();

	[GeneratedRegex(@"</(p|h[1-6]|table|ul|ol|blockquote)\s*>", RegexOptions.IgnoreCase)]
	private static partial Regex Paragraph();

	[GeneratedRegex(@"<br\s*/?>|</(div|li|tr)\s*>", RegexOptions.IgnoreCase)]
	private static partial Regex Breaking();

	[GeneratedRegex(@"<[^>]*>")]
	private static partial Regex Tag();

	[GeneratedRegex(@"[ \t\f\v]+")]
	private static partial Regex Spaces();

	[GeneratedRegex(@"[ ]*\n[ ]*")]
	private static partial Regex Edges();

	[GeneratedRegex(@"\n{3,}")]
	private static partial Regex Blank();
}
