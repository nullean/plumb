using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

/// <summary>
/// What a page says about itself to a browser tab, a search engine and a link preview. Everything is encoded where it is written. Give
/// <see cref="Canonical"/> and <see cref="Image"/> as absolute addresses: a crawler and a chat client do not know your host.
/// </summary>
public sealed record PageMeta
{
	/// <summary>The <c>&lt;title&gt;</c> and <c>og:title</c>. Without it the page keeps the module's title.</summary>
	public string? Title { get; init; }

	/// <summary>The <c>description</c> and <c>og:description</c>.</summary>
	public string? Description { get; init; }

	/// <summary><c>og:image</c>, and <c>twitter:card</c> as a large image.</summary>
	public string? Image { get; init; }

	/// <summary>The one address for this content: <c>&lt;link rel="canonical"&gt;</c> and <c>og:url</c>.</summary>
	public string? Canonical { get; init; }

	/// <summary><c>og:type</c>: <c>article</c> for a note, <c>website</c> (the default) for the rest.</summary>
	public string Type { get; init; } = "website";

	/// <summary>Asks search engines to leave the page out: <c>&lt;meta name="robots" content="noindex"&gt;</c>.</summary>
	public bool NoIndex { get; init; }

	/// <summary>
	/// A JSON-LD document as JSON text (<c>{"@context":"https://schema.org","@type":"Article",…}</c>). It is a data block, so a policy of
	/// <c>script-src 'self'</c> does not block it, and a <c>&lt;</c> in it is escaped so it cannot close the block.
	/// </summary>
	public string? JsonLd { get; init; }

	internal IHtmlContent Render()
	{
		var head = new HtmlContentBuilder();

		void Tag(string name, string? value, string attribute = "name")
		{
			if (!string.IsNullOrWhiteSpace(value))
				_ = head.AppendHtml($"<meta {attribute}=\"{Markup.Encode(name)}\" content=\"{Markup.Encode(value)}\">");
		}

		Tag("description", Description);
		if (NoIndex)
			Tag("robots", "noindex");
		if (!string.IsNullOrWhiteSpace(Canonical))
			_ = head.AppendHtml($"<link rel=\"canonical\" href=\"{Markup.Encode(Canonical)}\">");
		Tag("og:title", Title, "property");
		Tag("og:description", Description, "property");
		Tag("og:type", Type, "property");
		Tag("og:url", Canonical, "property");
		Tag("og:image", Image, "property");
		if (!string.IsNullOrWhiteSpace(Image))
			Tag("twitter:card", "summary_large_image");
		if (!string.IsNullOrWhiteSpace(JsonLd))
			_ = head.AppendHtml($"<script type=\"application/ld+json\">{JsonLd.Replace("<", "\\u003c", StringComparison.Ordinal)}</script>");
		return head;
	}
}

/// <summary>
/// Implemented by an item, or by a view model of your own, to say what its page is about. A show page of an item that implements it uses
/// it with no more wiring, and a composer's model that implements it does the same.
/// </summary>
public interface IHasPageMeta
{
	PageMeta? Meta { get; }
}
