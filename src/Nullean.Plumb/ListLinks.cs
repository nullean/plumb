using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb;

// the RFC 8288 Link header of a page: this request again, with the cursor of the page before or after
internal static class ListLinks
{
	public static void Write<T>(HttpContext context, Paged<T> page) where T : class
	{
		var links = new List<string>(2);
		if (page.Next is { } next)
			links.Add($"<{To(context.Request, next)}>; rel=\"next\"");
		if (page.Previous is { } previous)
			links.Add($"<{To(context.Request, previous)}>; rel=\"prev\"");
		if (links.Count > 0)
			context.Response.Headers[HeaderNames.Link] = string.Join(", ", links);
	}

	private static string To(HttpRequest request, string cursor)
	{
		var query = request
			.Query
			.Where(q => !q.Key.Equals("cursor", StringComparison.OrdinalIgnoreCase))
			.SelectMany(q => q.Value, (q, value) => new KeyValuePair<string, string?>(q.Key, value));
		// the first page has no cursor
		if (cursor.Length > 0)
			query = query.Append(new("cursor", cursor));
		return request.PathBase + request.Path + QueryString.Create(query).ToUriComponent();
	}
}
