using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// A button that acts where it is: htmx posts it, follows the answer back to the page it was pressed on, and takes one region of it.
internal static class InPlace
{
	// the header such a button sends
	private const string Stay = "Plumb-Stay";

	/// <summary>Says a request wants to stay on its page, so a refusal is a message and not a page.</summary>
	public static (string, string?)[] Header => Headers(null);

	private static (string, string?)[] Headers(string? at)
	{
		var from = at is null ? "" : $",\"{From}\":\"{JsonEncodedText.Encode(at, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
		return [("hx-headers", $"{{\"{Stay}\":\"true\"{from}}}")];
	}

	// the page the button was written on, which for a row htmx added is not the one in the address bar
	private const string From = "Plumb-From";

	public static (string, string?)[] Attributes(string action, string region, string? at) =>
		[
			("hx-post", action),
			("hx-target", "#" + region),
			("hx-select", "#" + region),
			("hx-swap", "outerHTML"),
			.. Headers(at),
			("hx-disabled-elt", "find button")
		];

	public static bool Asked(HttpContext context) => context.Request.Headers.ContainsKey(Stay) && context.Request.Headers.ContainsKey("HX-Request");

	/// <summary>The page the button was pressed on, when it is one of this site's; otherwise null.</summary>
	public static string? Back(HttpRequest request)
	{
		var written = request.Headers[From].ToString();
		if (Local(written))
			return written;
		if (!Uri.TryCreate(request.Headers["HX-Current-URL"], UriKind.Absolute, out var from))
			return null;
		// a path that starts with two slashes is another host to a browser
		return string.Equals(from.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
			!from.PathAndQuery.StartsWith("//", StringComparison.Ordinal) ? from.PathAndQuery : null;
	}

	// a browser reads two slashes, or one and a backslash, as the start of another host
	private static bool Local(string path) => path.Length > 0 && path[0] == '/' && (path.Length == 1 || path[1] is not ('/' or '\\'));

	// the item's own page is gone with it
	public static bool Gone(HttpRequest request, string back)
	{
		var deleted = request.PathBase.Add(request.Path).ToUriComponent();
		if (!deleted.EndsWith("/delete", StringComparison.Ordinal))
			return false;
		var item = deleted[..^"/delete".Length];
		var path = back.Split('?')[0];
		return path.Equals(item, StringComparison.OrdinalIgnoreCase) || path.StartsWith(item + "/", StringComparison.OrdinalIgnoreCase);
	}
}
