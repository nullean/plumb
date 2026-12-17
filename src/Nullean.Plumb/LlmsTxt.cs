using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

public static class LlmsTxtExtensions
{
	/// <summary>
	/// Serves <c>/llms.txt</c>: a markdown index of what the app lets anyone read, for agents. It lists each module's <c>GET</c> routes that need no
	/// sign-in (an <c>[AllowAnonymous]</c> or open one), and none that need a user, a role or a policy, so it never names a route the caller
	/// could not fetch. The forms (<c>/new</c>, <c>/edit</c>, <c>/delete</c>) and the validation routes are left out. The title and summary are one line each.
	/// </summary>
	public static IEndpointConventionBuilder MapLlmsTxt(this IEndpointRouteBuilder app, string title, string? summary = null, string pattern = "/llms.txt")
	{
		// a title that is not one line is refused now, not when the first agent asks
		_ = Write(title, summary, []);
		return app.MapMethods(pattern, [HttpMethods.Get], context =>
		{
			var rows = RouteTable.Rows(context.RequestServices.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints));
			context.Response.ContentType = "text/plain; charset=utf-8";
			context.Response.Headers.CacheControl = "public, max-age=3600";
			return context.Response.WriteAsync(Write(title, summary, rows), Encoding.UTF8, context.RequestAborted);
		}).ExcludeFromDescription();
	}

	internal static string Write(string title, string? summary, IReadOnlyList<(string Method, string Pattern, string Module, string Access)> rows)
	{
		if (string.IsNullOrWhiteSpace(title) || title.Any(char.IsControl) || (summary is not null && summary.Any(char.IsControl)))
			throw new ArgumentException("The title and the summary of llms.txt are one line each, and the title is not empty.");
		var text = new StringBuilder("# ").Append(title.Trim()).Append('\n');
		if (!string.IsNullOrWhiteSpace(summary))
			_ = text.Append("\n> ").Append(summary.Trim()).Append('\n');
		foreach (var module in rows
			.Where(r => r.Method == "GET" && r.Access is "anonymous" or "open" && !Hidden(r.Pattern))
			.GroupBy(r => r.Module)
			.OrderBy(g => g.Key, StringComparer.Ordinal))
		{
			_ = text.Append("\n## ").Append(module.Key).Append("\n\n");
			foreach (var row in module.OrderBy(r => r.Pattern, StringComparer.Ordinal))
				_ = text.Append("- [").Append(row.Pattern).Append("](").Append(row.Pattern).Append(")\n");
		}
		return text.ToString();
	}

	private static bool Hidden(string pattern) =>
		pattern.EndsWith("/new", StringComparison.Ordinal) || pattern.EndsWith("/edit", StringComparison.Ordinal) || pattern.EndsWith(
			"/delete",
			StringComparison.Ordinal
		) || pattern.Contains("/_", StringComparison.Ordinal);
}
