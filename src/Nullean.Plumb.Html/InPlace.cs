using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// A button that acts where it is: htmx posts it, follows the answer back to the page it was pressed on, and takes one region of it.
internal static class InPlace
{
	// the header such a button sends
	private const string Stay = "Plumb-Stay";

	/// <summary>Says a request wants to stay on its page, so a refusal is a message and not a page.</summary>
	public static (string, string?)[] Header => [("hx-headers", $"{{\"{Stay}\":\"true\"}}")];

	public static (string, string?)[] Attributes(string action, string region) =>
		[("hx-post", action), ("hx-target", "#" + region), ("hx-select", "#" + region), ("hx-swap", "outerHTML"), .. Header, ("hx-disabled-elt", "find button")];

	public static bool Asked(HttpContext context) => context.Request.Headers.ContainsKey(Stay) && context.Request.Headers.ContainsKey("HX-Request");

	/// <summary>The page the button was pressed on, when it is one of this site's; otherwise null.</summary>
	public static string? Back(HttpRequest request)
	{
		if (!Uri.TryCreate(request.Headers["HX-Current-URL"], UriKind.Absolute, out var from))
			return null;
		// a path that starts with two slashes is another host to a browser
		return string.Equals(from.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
			!from.PathAndQuery.StartsWith("//", StringComparison.Ordinal) ? from.PathAndQuery : null;
	}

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
