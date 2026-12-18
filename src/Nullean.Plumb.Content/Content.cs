using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Markdig;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Content;

/// <summary>One page of content: its front matter, its Markdown as written and its HTML.</summary>
public sealed record ContentPage(string Slug, string Title, string? Description, DateOnly? Date, int Order, string Url, string Markdown, string Html);

public sealed class ContentOptions
{
	/// <summary>The heading of the index page.</summary>
	public string Title { get; set; } = "Pages";

	/// <summary>
	/// Whether HTML written in a file reaches the page. Off by default: a file is text, and what it says is escaped, so a page cannot carry a
	/// script because somebody who may edit a file (or a pull request) put one there.
	/// </summary>
	public bool AllowHtml { get; set; }

	/// <summary>
	/// Whether a change to a <c>.md</c> file is seen without a restart: the provider is watched, and the pages, the feed and the sitemap are read again when it says
	/// something changed (a file that cannot be read yet, half written, keeps the last pages that were good). Null, the default, is on in <c>Development</c> and off elsewhere:
	/// a deployed site's files do not change under it, and a watch is a handle the operating system counts.
	/// </summary>
	public bool? ReloadOnChange { get; set; }

	/// <summary>
	/// Whether fenced code of a known language (<c>csharp</c>, <c>javascript</c>/<c>typescript</c>, <c>json</c>, <c>bash</c>, <c>sql</c>, <c>yaml</c>) is coloured, as the page is made: spans of
	/// <c>tok-comment</c>, <c>tok-string</c>, <c>tok-number</c> and <c>tok-keyword</c>, which the default stylesheet colours for light and dark. On by default; a block of another
	/// language, or none, is written as it was.
	/// </summary>
	public bool Highlight { get; set; } = true;
}

/// <summary>The pages of one folder, for a menu or a list in a layout: what <c>MapContent</c> found, in order.</summary>
public sealed class ContentSection : IEndpointConventionBuilder
{
	private readonly Func<IReadOnlyList<ContentPage>> _pages;
	private readonly IEndpointConventionBuilder _routes;

	public ContentSection(IReadOnlyList<ContentPage> pages, IEndpointConventionBuilder routes) : this(() => pages, routes)
	{ }

	internal ContentSection(Func<IReadOnlyList<ContentPage>> pages, IEndpointConventionBuilder routes) => (_pages, _routes) = (pages, routes);

	/// <summary>By <c>order</c> in the front matter, then newest first for those with a date, then by title. Drafts are not here. After a reload (<see cref="ContentOptions.ReloadOnChange"/>) it is the pages as they now are.</summary>
	public IReadOnlyList<ContentPage> Pages => _pages();

	public void Add(Action<EndpointBuilder> convention) => _routes.Add(convention);

	public void Finally(Action<EndpointBuilder> finallyConvention) => _routes.Finally(finallyConvention);
}

public static class ContentExtensions
{
	private const string Index = "index";

	// a feed is the latest of what was written, not all of it
	private const int FeedLength = 50;

	/// <summary>
	/// Serves the <c>.md</c> files of <paramref name="files"/> under <paramref name="pattern"/>: <c>/docs/</c> lists them, <c>/docs/intro</c> is
	/// <c>intro.md</c> in the app's layout (the same one a module's pages use), <c>/docs/intro.md</c> or <c>Accept: text/markdown</c> is the Markdown
	/// as written, and a file named <c>index.md</c> is shown above the list. Files are read when this is called, and read again when one changes in Development (<see cref="ContentOptions.ReloadOnChange"/>); elsewhere a change is seen after a restart.
	/// A file may start with front matter between <c>---</c> lines: <c>title</c>, <c>description</c>, <c>date</c> (<c>2026-01-31</c>),
	/// <c>order</c> and <c>draft: true</c>. A page is an <c>ETag</c>ged, revalidated response.
	/// </summary>
	public static ContentSection MapContent(this IEndpointRouteBuilder app, string pattern, IFileProvider files, Action<ContentOptions>? configure = null)
	{
		var options = new ContentOptions();
		configure?.Invoke(options);
		var pipeline = Pipeline(options);
		var root = pattern.TrimEnd('/');
		var state = new State { Now = Load(files, root, pipeline) };
		var group = app.MapGroup(root);

		_ = group.MapGet("/", context =>
		{
			var now = state.Now;
			return Answer(context, options, now.FeedPath, options.Title, Listing(options, now.Pages, now.Intro, pipeline, context), null, null);
		});
		// pages that have a date are a feed, newest first: written by a person, so what a reader subscribes to
		_ = group.MapGet("/feed.atom", context =>
		{
			var now = state.Now;
			if (now.Dated.Length == 0)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return Task.CompletedTask;
			}
			var origin = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";
			context.Response.ContentType = "application/atom+xml; charset=utf-8";
			context.Response.Headers.CacheControl = "public, max-age=3600";
			return context.Response.WriteAsync(
				AtomFeed.Render(
					options.Title,
					$"{origin}{root}/feed.atom",
					[
						.. now.Dated.Select(
							p => new AtomEntry(
								p.Title,
								origin + p.Url,
								new DateTimeOffset(p.Date!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
								p.Description
							)
						)
					]
				),
				context.RequestAborted
			);
		});
		// the slug is read from the route values, not bound: a RequestDelegate is what stays clear of reflection
#pragma warning disable ASP0018
		_ = group.MapGet("/{**slug}", async context =>
		{
			var now = state.Now;
			var slug = (string?)context.Request.RouteValues["slug"] ?? "";
			var raw = slug.EndsWith(".md", StringComparison.Ordinal);
			if (raw)
				slug = slug[..^3];
			if (!now.BySlug.TryGetValue(slug, out var page))
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			await Answer(context, options, now.FeedPath, page.Title, Body(page), page, raw).ConfigureAwait(false);
		});
#pragma warning restore ASP0018
		// found by /sitemap.xml when the app has one, with the page's date as its lastmod; asked for each time, so a reload is seen
		app.AddToSitemap(() =>
		{
			var now = state.Now;
			return [
				(root.Length == 0 ? "/" : root + "/", null),
				.. now.Pages.Select(p => (p.Url, p.Date is { } d ? (DateTimeOffset?)new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null))
			];
		});
		Watch(app, files, options, root, pipeline, state);
		return new ContentSection(() => state.Now.Pages, group);
	}

	// what the folder holds now; swapped whole, so a request sees one folder and never half of a reload
	private sealed class State
	{
		public volatile Snapshot Now = null!;
	}

	private sealed class Snapshot(ContentPage[] pages, string? intro, string root)
	{
		public ContentPage[] Pages { get; } = pages;

		public string? Intro { get; } = intro;

		public Dictionary<string, ContentPage> BySlug { get; } = pages.ToDictionary(p => p.Slug, StringComparer.Ordinal);

		public ContentPage[] Dated { get; } = [.. pages.Where(p => p.Date is not null).OrderByDescending(p => p.Date).Take(FeedLength)];

		public string? FeedPath { get; } = pages.Any(p => p.Date is not null) ? $"{root}/feed.atom" : null;
	}

	private static Snapshot Load(IFileProvider files, string root, MarkdownPipeline pipeline)
	{
		var found = new List<ContentPage>();
		string? intro = null;
		Read(files, "", root, pipeline, found, ref intro);
		var pages = found
			.OrderBy(p => p.Order)
			.ThenByDescending(p => p.Date ?? DateOnly.MinValue)
			.ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
			.ToArray();
		return new Snapshot(pages, intro, root);
	}

	private static void Watch(IEndpointRouteBuilder app, IFileProvider files, ContentOptions options, string root, MarkdownPipeline pipeline, State state)
	{
		var on = options.ReloadOnChange ?? (app.ServiceProvider.GetService<IHostEnvironment>()?.IsDevelopment() == true);
		if (!on)
			return;
		var registration = ChangeToken.OnChange(() => files.Watch("**/*.md"), () =>
		{
			try
			{
				state.Now = Load(files, root, pipeline);
			}
			// this runs where a file system watcher calls, where an exception would end the process: whatever went wrong, the pages that were good stay and the next change tries again
			catch (Exception e) when (e is not OutOfMemoryException)
			{
				app.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb.Content").LogWarning(
					e,
					"The content of {Root} could not be read again and is as it was.",
					root
				);
			}
		});
		_ = app.ServiceProvider.GetService<IHostApplicationLifetime>()?.ApplicationStopping.Register(registration.Dispose);
	}

	private static MarkdownPipeline Pipeline(ContentOptions options)
	{
		var builder = new MarkdownPipelineBuilder().UsePipeTables().UseAutoIdentifiers().UseTaskLists().UseAutoLinks();
		if (options.Highlight)
			builder.Extensions.Add(new HighlightExtension());
		return (options.AllowHtml ? builder : builder.DisableHtml()).Build();
	}

	private static void Read(IFileProvider files, string folder, string root, MarkdownPipeline pipeline, List<ContentPage> into, ref string? intro)
	{
		foreach (var entry in files.GetDirectoryContents(folder).OrderBy(e => e.Name, StringComparer.Ordinal))
		{
			var path = folder.Length == 0 ? entry.Name : $"{folder}/{entry.Name}";
			if (entry.IsDirectory)
			{
				Read(files, path, root, pipeline, into, ref intro);
				continue;
			}
			if (!entry.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
				continue;
			using var stream = entry.CreateReadStream();
			using var reader = new StreamReader(stream, Encoding.UTF8);
			var (front, markdown) = Split(reader.ReadToEnd());
			var slug = Slug(path[..^3]);
			if (slug.Length == 0 || front.GetValueOrDefault("draft") == "true")
				continue;
			if (slug == Index)
			{
				intro = markdown;
				continue;
			}
			var title = front.GetValueOrDefault("title") is { Length: > 0 } t ? t : FirstHeading(markdown) ?? Humanize(slug[(slug.LastIndexOf('/') + 1)..]);
			into.Add(
				new ContentPage(
					slug,
					title,
					front.GetValueOrDefault("description"),
					DateOnly.TryParseExact(front.GetValueOrDefault("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
						? date
						: null,
					int.TryParse(front.GetValueOrDefault("order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue,
					$"{root}/{slug}",
					markdown,
					Markdown.ToHtml(markdown, pipeline)
				)
			);
		}
	}

	/// <summary>The front matter's <c>key: value</c> lines, and what follows it. A file that does not start with <c>---</c> has no front matter.</summary>
	internal static (Dictionary<string, string> Front, string Markdown) Split(string text)
	{
		var front = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var lines = text.ReplaceLineEndings("\n").Split('\n');
		if (lines.Length == 0 || lines[0].TrimEnd() != "---")
			return (front, text.ReplaceLineEndings("\n"));
		var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
		if (end < 0)
			return (front, text.ReplaceLineEndings("\n"));
		foreach (var line in lines[1..end])
		{
			var colon = line.IndexOf(':', StringComparison.Ordinal);
			if (colon <= 0)
				continue;
			var value = line[(colon + 1)..].Trim();
			if (value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'')
				value = value[1..^1];
			front[line[..colon].Trim()] = value;
		}
		return (front, string.Join('\n', lines[(end + 1)..]).TrimStart('\n'));
	}

	/// <summary>A file's address: lower case, words and dashes, so no file name can be read as anything but a name.</summary>
	internal static string Slug(string path) =>
		string.Join(
			'/',
			path
				.Split('/')
				.Select(s => new string([.. s.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '-')]).Trim('-'))
				.Where(s => s.Length > 0)
		);

	private static string? FirstHeading(string markdown) => markdown.Split('\n').FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim();

	private static string Humanize(string slug) => slug.Length == 0 ? slug : char.ToUpperInvariant(slug[0]) + slug[1..].Replace('-', ' ');

	private static string Body(ContentPage page) => $"<main id=\"main\"><article>{page.Html}</article></main>";

	private static string Listing(ContentOptions options, ContentPage[] pages, string? intro, MarkdownPipeline pipeline, HttpContext context)
	{
		var text = new StringBuilder("<main id=\"main\">");
		_ = text.Append("<h1>").Append(WebUtility.HtmlEncode(options.Title)).Append("</h1>");
		if (intro is not null)
			_ = text.Append("<article>").Append(Markdown.ToHtml(intro, pipeline)).Append("</article>");
		_ = text.Append("<ul>");
		foreach (var page in pages)
		{
			_ = text
				.Append("<li><a href=\"")
				.Append(WebUtility.HtmlEncode(context.Request.PathBase + page.Url))
				.Append("\">")
				.Append(WebUtility.HtmlEncode(page.Title))
				.Append("</a>");
			if (page.Description is { Length: > 0 })
				_ = text.Append(" &mdash; ").Append(WebUtility.HtmlEncode(page.Description));
			_ = text.Append("</li>");
		}
		return text.Append("</ul></main>").ToString();
	}

	private static async Task Answer(HttpContext context, ContentOptions options, string? feed, string title, string body, ContentPage? page, bool? raw)
	{
		var response = context.Response;
		response.Headers.Vary = HeaderNames.Accept;
		var markdown = page is not null && (raw == true || WantsMarkdown(context.Request));
		var tag = $"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((markdown ? "m" : "h") + (page?.Markdown ?? body))))[..16]}\"";
		response.Headers.ETag = tag;
		response.Headers.CacheControl = "no-cache";
		if (context.Request.Headers.IfNoneMatch.ToString() == tag)
		{
			response.StatusCode = StatusCodes.Status304NotModified;
			return;
		}
		if (markdown)
		{
			response.ContentType = "text/markdown; charset=utf-8";
			await response.WriteAsync(page!.Markdown, context.RequestAborted).ConfigureAwait(false);
			return;
		}
		if (page is not null)
			response.Headers.Append("Link", $"<{context.Request.PathBase}{page.Url}.md>; rel=\"alternate\"; type=\"text/markdown\"");
		if (feed is not null)
			context.AddHeadLink("alternate", "application/atom+xml", $"{context.Request.PathBase}{feed}", options.Title);
		await context.WriteHtmlPageAsync(title, new Microsoft.AspNetCore.Html.HtmlString(body)).ConfigureAwait(false);
	}

	// markdown only when it is asked for ahead of html; */* is a page
	internal static bool WantsMarkdown(HttpRequest request)
	{
		var accept = request.GetTypedHeaders().Accept;

		double Quality(string type) =>
			accept.Where(a => a.MediaType.Equals(type, StringComparison.OrdinalIgnoreCase)).Select(a => a.Quality ?? 1).DefaultIfEmpty(0).Max();

		return Quality("text/markdown") > Quality("text/html");
	}
}
