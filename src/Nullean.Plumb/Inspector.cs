using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb;

public static class InspectorExtensions
{
	/// <summary>
	/// Serves a page of what Plumb mapped (<c>/_plumb</c> unless said otherwise): each module with the method, route and who may call it, and the
	/// representations the app offers. Only in Development; anywhere else the route is not found. It is plain HTML with no script, and nothing in it is
	/// read from a request.
	/// </summary>
	public static IEndpointConventionBuilder MapInspector(this IEndpointRouteBuilder app, string pattern = "/_plumb") =>
		app.MapMethods(pattern, [HttpMethods.Get], context =>
		{
			if (context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() != true)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return Task.CompletedTask;
			}
			var rows = RouteTable.Rows(context.RequestServices.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints));
			var offered = context.RequestServices.GetServices<IRepresentation>().OrderBy(r => r.Preference).Select(r => $"{r.Type}/{r.Subtype}");
			context.Response.ContentType = "text/html; charset=utf-8";
			context.Response.Headers.CacheControl = "no-store";
			return context.Response.WriteAsync(Page(rows, offered), context.RequestAborted);
		}).ExcludeFromDescription();

	internal static string Page(IReadOnlyList<(string Method, string Pattern, string Module, string Access)> rows, IEnumerable<string> offered)
	{
		var text = new StringBuilder("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Plumb</title>");
		_ = text.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta name=\"color-scheme\" content=\"light dark\">");
		_ = text.Append(
			"<style>body{font:15px/1.5 system-ui;margin:2rem auto;max-inline-size:60rem;padding-inline:1rem}table{border-collapse:collapse;inline-size:100%}"
		);
		_ = text.Append(
			"td,th{text-align:start;padding:.2rem .6rem;border-block-end:1px solid #8884}code{font-family:ui-monospace,monospace}</style></head><body><main>"
		);
		_ = text
			.Append("<h1>Plumb</h1><p>Representations: ")
			.Append(string.Join(", ", offered.Select(o => $"<code>{WebUtility.HtmlEncode(o)}</code>")))
			.Append("</p>");
		foreach (var module in rows.GroupBy(r => r.Module).OrderBy(g => g.Key, StringComparer.Ordinal))
		{
			_ = text
				.Append("<h2>")
				.Append(WebUtility.HtmlEncode(module.Key))
				.Append("</h2><table><thead><tr><th>Method</th><th>Route</th><th>Access</th></tr></thead><tbody>");
			foreach (var row in module)
				_ = text
					.Append("<tr><td><code>")
					.Append(WebUtility.HtmlEncode(row.Method))
					.Append("</code></td><td><code>")
					.Append(WebUtility.HtmlEncode(row.Pattern))
					.Append("</code></td><td>")
					.Append(WebUtility.HtmlEncode(row.Access))
					.Append("</td></tr>");
			_ = text.Append("</tbody></table>");
		}
		return text.Append("</main></body></html>").ToString();
	}
}
