using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>The items a module offers to <c>MapSitemap()</c>: <c>f.Sitemap.Use((notes, cancellation) =&gt; notes.Published(cancellation))</c>.</summary>
public sealed class SitemapOperation<T, TService> where T : class where TService : class
{
	internal Func<TService, CancellationToken, IAsyncEnumerable<T>>? Call;
	internal Func<T, DateTimeOffset?>? Modified;

	internal bool HasCall => Call is not null;

	/// <summary>What is in the sitemap: every item that should be found, usually the public ones.</summary>
	public SitemapOperation<T, TService> Use(Func<TService, CancellationToken, IAsyncEnumerable<T>> call)
	{
		Call = call;
		return this;
	}

	/// <summary>When an item last changed, for its <c>lastmod</c>. Without it the entry has none, which is better than a wrong one.</summary>
	public SitemapOperation<T, TService> LastModified(Func<T, DateTimeOffset?> modified)
	{
		Modified = modified;
		return this;
	}
}

internal sealed record SitemapUrl(string Path, DateTimeOffset? LastModified);

// what each module that opted in can list, found by MapSitemap()
internal sealed class SitemapSources
{
	public ConcurrentQueue<Func<HttpContext, IAsyncEnumerable<SitemapUrl>>> Sources { get; } = [];

	public string? Pattern { get; set; }
}

public static class SiteFiles
{
	// the sitemap protocol allows 50,000 urls a file
	private const int Limit = 50_000;

	/// <summary>
	/// Offers addresses of the app's own to <c>/sitemap.xml</c>, for pages that are not a module's (<c>MapContent</c> calls this for its pages). The addresses are
	/// paths from the app's root, as the routes are; the sitemap makes them absolute. Without <c>AddModules()</c> there is no sitemap, and nothing happens.
	/// </summary>
	public static void AddToSitemap(this IEndpointRouteBuilder app, IReadOnlyCollection<(string Path, DateTimeOffset? LastModified)> pages)
	{
		if (app.ServiceProvider.GetService<SitemapSources>() is not { } sources)
			return;
		var urls = pages.Select(p => new SitemapUrl(p.Path, p.LastModified)).ToArray();
		sources.Sources.Enqueue(_ => Yield(urls));

		static async IAsyncEnumerable<SitemapUrl> Yield(SitemapUrl[] urls)
		{
			foreach (var url in urls)
				yield return url;
			await Task.CompletedTask.ConfigureAwait(false);
		}
	}

	/// <summary>As <see cref="AddToSitemap(IEndpointRouteBuilder, IReadOnlyCollection{ValueTuple{string, DateTimeOffset?}})"/>, for pages that change: the addresses are asked for each time the sitemap is.</summary>
	public static void AddToSitemap(this IEndpointRouteBuilder app, Func<IReadOnlyCollection<(string Path, DateTimeOffset? LastModified)>> pages)
	{
		if (app.ServiceProvider.GetService<SitemapSources>() is not { } sources)
			return;
		sources.Sources.Enqueue(_ => Yield([.. pages().Select(p => new SitemapUrl(p.Path, p.LastModified))]));

		static async IAsyncEnumerable<SitemapUrl> Yield(SitemapUrl[] urls)
		{
			foreach (var url in urls)
				yield return url;
			await Task.CompletedTask.ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Serves <c>/sitemap.xml</c>: the list of each module that declares <c>f.Sitemap</c>, and each item it yields, with their
	/// <c>lastmod</c> when the module says it. Addresses are absolute, from the request's scheme, host and path base. More than 50,000 urls are
	/// cut off at the limit and logged: split a larger site into sitemaps of your own.
	/// </summary>
	public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder app, string pattern = "/sitemap.xml")
	{
		var sources = app.ServiceProvider.GetRequiredService<SitemapSources>();
		sources.Pattern = pattern;
		return app.MapMethods(pattern, [HttpMethods.Get], async context =>
		{
			var response = context.Response;
			response.ContentType = "application/xml; charset=utf-8";
			response.Headers.CacheControl = "public, max-age=3600";
			var origin = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";
			await using var writer = XmlWriter.Create(response.Body, new XmlWriterSettings { Async = true, Indent = true, Encoding = new UTF8Encoding(false) });
			await writer.WriteStartDocumentAsync().ConfigureAwait(false);
			await writer.WriteStartElementAsync(null, "urlset", "http://www.sitemaps.org/schemas/sitemap/0.9").ConfigureAwait(false);
			var count = 0;
			foreach (var source in sources.Sources)
			{
				await foreach (var url in source(context).WithCancellation(context.RequestAborted).ConfigureAwait(false))
				{
					if (++count > Limit)
					{
						context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb").LogWarning(
							"The sitemap stops at {Limit} urls: split it into sitemaps of your own.",
							Limit
						);
						break;
					}
					await writer.WriteStartElementAsync(null, "url", null).ConfigureAwait(false);
					await writer.WriteElementStringAsync(null, "loc", null, origin + url.Path).ConfigureAwait(false);
					if (url.LastModified is { } modified)
						await writer.WriteElementStringAsync(
							null,
							"lastmod",
							null,
							modified.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
						).ConfigureAwait(false);
					await writer.WriteEndElementAsync().ConfigureAwait(false);
				}
			}
			await writer.WriteEndElementAsync().ConfigureAwait(false);
			await writer.WriteEndDocumentAsync().ConfigureAwait(false);
		});
	}

	/// <summary>
	/// Serves <c>/robots.txt</c>: everything is allowed except the <paramref name="disallow"/> prefixes, and a <c>Sitemap:</c> line points
	/// at <c>MapSitemap()</c> when it was called.
	/// </summary>
	public static IEndpointConventionBuilder MapRobots(this IEndpointRouteBuilder app, params string[] disallow) =>
		app.MapMethods("/robots.txt", [HttpMethods.Get], context =>
		{
			var text = new StringBuilder("User-agent: *\n");
			if (disallow.Length == 0)
				_ = text.Append("Disallow:\n");
			foreach (var prefix in disallow)
				_ = text.Append("Disallow: ").Append(prefix).Append('\n');
			if (context.RequestServices.GetRequiredService<SitemapSources>().Pattern is { } sitemap)
				_ = text
					.Append("\nSitemap: ")
					.Append(context.Request.Scheme)
					.Append("://")
					.Append(context.Request.Host)
					.Append(context.Request.PathBase)
					.Append(sitemap)
					.Append('\n');
			context.Response.ContentType = "text/plain; charset=utf-8";
			context.Response.Headers.CacheControl = "public, max-age=3600";
			return context.Response.WriteAsync(text.ToString(), context.RequestAborted);
		});
}
