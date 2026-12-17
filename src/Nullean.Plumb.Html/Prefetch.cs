using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// Speculation rules that fetch the page a link leads to when the pointer rests on it, so the click is nearly instant. The rules are a
// file of their own, named by a header, because an inline <script type="speculationrules"> is blocked by script-src 'self'. A browser
// without them (Firefox, Safari) ignores the header. It only ever fetches GET, which a module keeps free of side effects.
internal static class Prefetch
{
	public const string Path = "/_plumb/prefetch.json";

	private static readonly byte[] Rules = Encoding.UTF8.GetBytes(
		"{\"prefetch\":[{\"where\":{\"and\":[{\"href_matches\":\"/*\"},{\"not\":{\"selector_matches\":\"[rel~=nofollow],[data-no-prefetch],[download]\"}}]},\"eagerness\":\"moderate\"}]}"
	);

	public static Task Serve(HttpContext context, RequestDelegate next)
	{
		var request = context.Request;
		if (HttpMethods.IsGet(request.Method) && request.Path.Value is { } path && path.EndsWith(Path, StringComparison.Ordinal))
		{
			var response = context.Response;
			response.ContentType = "application/speculationrules+json";
			response.Headers.CacheControl = "public, max-age=86400";
			response.ContentLength = Rules.Length;
			return response.Body.WriteAsync(Rules, context.RequestAborted).AsTask();
		}
		// named on a page and on nothing else
		context.Response.OnStarting(
			static state =>
			{
				var http = (HttpContext)state;
				if (
					http.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true &&
					!http.Response.Headers.ContainsKey("Speculation-Rules")
				)
					http.Response.Headers["Speculation-Rules"] = $"\"{http.Request.PathBase}{Path}\"";
				return Task.CompletedTask;
			},
			context
		);
		return next(context);
	}
}

internal sealed class PrefetchFilter : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use(Prefetch.Serve);
			next(app);
		};
}
