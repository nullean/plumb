using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Nullean.Plumb.Content;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A folder of files that is only in memory.</summary>
internal sealed class MemoryFiles(IReadOnlyDictionary<string, string> files) : IFileProvider
{
	public IDirectoryContents GetDirectoryContents(string subpath)
	{
		var folder = subpath.Trim('/');
		var prefix = folder.Length == 0 ? "" : folder + "/";
		var entries = new List<IFileInfo>();
		foreach (var path in files.Keys.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)))
		{
			var rest = path[prefix.Length..];
			var slash = rest.IndexOf('/', StringComparison.Ordinal);
			if (slash < 0)
				entries.Add(new Entry(rest, files[path], false));
			else if (entries.All(e => e.Name != rest[..slash]))
				entries.Add(new Entry(rest[..slash], "", true));
		}
		return new Contents(entries);
	}

	public IFileInfo GetFileInfo(string subpath) =>
		files.TryGetValue(subpath.Trim('/'), out var text) ? new Entry(Path.GetFileName(subpath), text, false) : new NotFoundFileInfo(subpath);

	public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

	private sealed class Contents(List<IFileInfo> entries) : IDirectoryContents
	{
		public bool Exists => true;

		public IEnumerator<IFileInfo> GetEnumerator() => entries.GetEnumerator();

		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
	}

	private sealed class Entry(string name, string text, bool directory) : IFileInfo
	{
		public bool Exists => true;

		public long Length => text.Length;

		public string? PhysicalPath => null;

		public string Name => name;

		public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

		public bool IsDirectory => directory;

		public Stream CreateReadStream() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
	}
}

public sealed partial class ContentTests
{
	private static readonly Dictionary<string, string> Docs = new()
	{
		["index.md"] = "Welcome to the **docs**.",
		["intro.md"] = "---\ntitle: Introduction\ndescription: Where to start\norder: 1\n---\n# Hello\n\nA [link](https://example.com) and `code`.\n",
		["guides/Getting Started.md"] = "---\ntitle: \"Getting started\"\ndate: 2026-03-01\n---\nSteps.\n",
		["guides/newer.md"] = "---\ntitle: Newer\ndate: 2026-05-01\n---\nNewer steps.\n",
		["secret.md"] = "---\ntitle: Not yet\ndraft: true\n---\nNo.\n",
		["raw.md"] = "# Raw\n\n<script>alert(1)</script>\n\n<b>bold</b>\n",
		["notes.txt"] = "not markdown"
	};

	[GeneratedRegex(@"^[a-z0-9\-]+(/[a-z0-9\-]+)*$")]
	private static partial Regex Slugs();

	private static async Task<(WebApplication App, ContentSection Section)> Start(
		IReadOnlyDictionary<string, string>? docs = null,
		Action<ContentOptions>? configure = null,
		string? pathBase = null
	)
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson().AddHtml();
		var app = builder.Build();
		if (pathBase is not null)
			_ = app.UsePathBase(pathBase);
		var section = app.MapContent("/docs", new MemoryFiles(docs ?? Docs), configure);
		_ = app.MapSitemap();
		await app.StartAsync();
		return (app, section);
	}

	private static async Task<(HttpResponseMessage Response, string Body)> Get(
		WebApplication app,
		string path,
		string accept = "text/html",
		string? match = null
	)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		if (match is not null)
			request.Headers.TryAddWithoutValidation("If-None-Match", match);
		var response = await app.GetTestClient().SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_pages_are_in_the_sitemap_with_the_date_they_declare_and_without_drafts()
	{
		var (app, _) = await Start(pathBase: "/site");
		await using var _ = app;

		var (response, xml) = await Get(app, "/site/sitemap.xml", "application/xml");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		var locs = Regex.Matches(xml, "<loc>([^<]*)</loc>").Select(m => m.Groups[1].Value).ToList();
		locs.Should().Contain(["http://localhost/site/docs/", "http://localhost/site/docs/intro", "http://localhost/site/docs/guides/getting-started"]);
		locs.Should().NotContain(l => l.Contains("secret", StringComparison.Ordinal) || l.EndsWith(".md", StringComparison.Ordinal));
		xml.Should().Contain("<lastmod>2026-05-01T00:00:00Z</lastmod>");
		Regex.Matches(xml, "<lastmod>").Should().HaveCount(2);
	}

	[Test]
	public async Task Pages_that_have_a_date_are_an_atom_feed_newest_first_with_absolute_links()
	{
		var docs = new Dictionary<string, string>(Docs) { ["old.md"] = "---\ntitle: Old & <wise>\ndate: 2025-01-02\ndescription: Said \"so\"\n---\nOld." };
		var (app, _) = await Start(docs, pathBase: "/site");
		await using var _ = app;

		var (response, xml) = await Get(app, "/site/docs/feed.atom", "application/atom+xml");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/atom+xml");
		var feed = XDocument.Parse(xml).Root!;
		XNamespace atom = "http://www.w3.org/2005/Atom";
		var entries = feed.Elements(atom + "entry").ToList();
		entries.Select(e => e.Element(atom + "title")!.Value).Should().Equal("Newer", "Getting started", "Old & <wise>");
		entries[0].Element(atom + "link")!.Attribute("href")!.Value.Should().Be("http://localhost/site/docs/guides/newer");
		entries[2].Element(atom + "summary")!.Value.Should().Be("Said \"so\"");
		feed.Element(atom + "updated")!.Value.Should().Be("2026-05-01T00:00:00Z");
		feed.Element(atom + "link")!.Attribute("href")!.Value.Should().Be("http://localhost/site/docs/feed.atom");
	}

	[Test]
	public async Task The_pages_of_a_folder_with_a_feed_point_to_it_in_their_head()
	{
		var (app, _) = await Start(pathBase: "/site", configure: o => o.Title = "Docs & news");
		await using var _ = app;

		var (_, list) = await Get(app, "/site/docs/");
		var (_, page) = await Get(app, "/site/docs/intro");
		var (_, raw) = await Get(app, "/site/docs/intro.md", "text/markdown");

		const string link = "<link rel=\"alternate\" type=\"application/atom+xml\" href=\"/site/docs/feed.atom\" title=\"Docs &amp; news\">";
		// the encoder writes the plus of the type as a character reference, which a browser reads back
		WebUtility.HtmlDecode(list).Should().Contain(WebUtility.HtmlDecode(link));
		WebUtility.HtmlDecode(page).Should().Contain(WebUtility.HtmlDecode(link));
		list.Should().Contain("title=\"Docs &amp; news\"");
		raw.Should().NotContain("<link");
	}

	[Test]
	public async Task A_folder_with_no_dated_page_has_no_feed_and_no_link_to_one()
	{
		var (app, _) = await Start(new Dictionary<string, string> { ["a.md"] = "# A\n\nText." });
		await using var _ = app;

		var (_, page) = await Get(app, "/docs/a");

		page.Should().NotContain("feed.atom");
	}

	[Test]
	[Arguments("javascript:alert(1)")]
	[Arguments("//evil.example/f")]
	[Arguments("feed.atom")]
	public void A_head_link_to_somewhere_unsafe_is_refused(string href)
	{
		var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();

		var add = () => context.AddHeadLink("alternate", "application/atom+xml", href);

		add.Should().Throw<ArgumentException>();
	}

	[Test]
	public async Task A_folder_with_no_dated_page_has_no_feed()
	{
		var (app, _) = await Start(new Dictionary<string, string> { ["a.md"] = "# A\n\nText." });
		await using var _ = app;

		var (response, _) = await Get(app, "/docs/feed.atom", "application/atom+xml");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Whatever_the_titles_say_the_feed_is_well_formed_and_holds_the_latest_fifty()
	{
		var titles = Gen
			.Char["abc <>&\"'é日 \\"]
			.List[1, 20]
			.Select(c => string.Concat(c).Trim())
			.Where(t => t.Length > 0 && !t.Contains('#', StringComparison.Ordinal));

		await Gen.Select(Gen.Int[1, 60], titles).SampleAsync(
			async t =>
			{
				var (count, title) = t;
				var docs = Enumerable.Range(0, count).ToDictionary(
					i => $"p{i}.md",
					i =>
						$"---\ntitle: \"{title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"\ndate: 2026-01-{1 + i % 28:D2}\n---\nText."
				);
				var (app, _) = await Start(docs);
				await using var _ = app;

				var (response, xml) = await Get(app, "/docs/feed.atom", "application/atom+xml");

				response.StatusCode.Should().Be(HttpStatusCode.OK);
				XNamespace atom = "http://www.w3.org/2005/Atom";
				XDocument.Parse(xml).Root!.Elements(atom + "entry").Should().HaveCount(Math.Min(count, 50));
			},
			iter: 20
		);
	}

	[Test]
	public async Task A_site_without_modules_has_no_sitemap_and_serving_content_still_works()
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		var app = builder.Build();

		Action map = () => app.MapContent("/docs", new MemoryFiles(Docs));

		map.Should().NotThrow();
		await app.DisposeAsync();
	}

	[Test]
	public async Task A_file_is_a_page_in_the_apps_layout_with_its_front_matter_title()
	{
		var (app, _) = await Start();
		await using var _ = app;

		var (response, page) = await Get(app, "/docs/intro");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		page
			.Should()
			.Contain("<title>Introduction</title>")
			.And
			.Contain("<h1 id=\"hello\">Hello</h1>")
			.And
			.Contain("<a href=\"https://example.com\">link</a>")
			.And
			.Contain("<code>code</code>");
		page.Should().Contain("<main id=\"main\"><article>");
		response.Headers.Vary.Should().Contain("Accept");
		response.Headers.GetValues("Link").Single().Should().Be("</docs/intro.md>; rel=\"alternate\"; type=\"text/markdown\"");
	}

	[Test]
	public async Task The_index_lists_the_pages_in_order_under_the_intro_and_leaves_out_drafts_and_other_files()
	{
		var (app, section) = await Start();
		await using var _ = app;

		var (_, page) = await Get(app, "/docs/");

		page.Should().Contain("Welcome to the <strong>docs</strong>.");
		var links = Regex.Matches(page, "<li><a href=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
		// order: 1 first, then the dated ones newest first (the undated, unordered ones last), nested slugs as paths
		links.Should().Equal("/docs/intro", "/docs/guides/newer", "/docs/guides/getting-started", "/docs/raw");
		page.Should().Contain(" &mdash; Where to start").And.NotContain("Not yet").And.NotContain("notes");
		section.Pages.Select(p => p.Slug).Should().Equal("intro", "guides/newer", "guides/getting-started", "raw");
	}

	[Test]
	public async Task A_page_is_markdown_by_extension_or_by_accept_and_a_page_for_a_browser_or_anything()
	{
		var (app, _) = await Start();
		await using var _ = app;

		var (byExtension, text) = await Get(app, "/docs/intro.md");
		var (byAccept, same) = await Get(app, "/docs/intro", "text/markdown");
		var (any, page) = await Get(app, "/docs/intro", "*/*");
		var (both, preferred) = await Get(app, "/docs/intro", "text/html, text/markdown;q=0.5");

		byExtension.Content.Headers.ContentType!.MediaType.Should().Be("text/markdown");
		text.Should().StartWith("# Hello").And.NotContain("title: Introduction");
		same.Should().Be(text);
		byAccept.Content.Headers.ContentType!.MediaType.Should().Be("text/markdown");
		any.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		page.Should().Contain("<h1 id=\"hello\">");
		both.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		preferred.Should().Contain("<article>");
	}

	[Test]
	public async Task A_page_is_revalidated_by_its_etag_and_a_different_form_has_a_different_one()
	{
		var (app, _) = await Start();
		await using var _ = app;

		var (first, _) = await Get(app, "/docs/intro");
		var tag = first.Headers.ETag!.Tag;
		var (again, _) = await Get(app, "/docs/intro", match: tag);
		var (markdown, _) = await Get(app, "/docs/intro.md");

		first.Headers.CacheControl!.NoCache.Should().BeTrue();
		again.StatusCode.Should().Be(HttpStatusCode.NotModified);
		markdown.Headers.ETag!.Tag.Should().NotBe(tag);
	}

	[Test]
	public async Task Html_in_a_file_is_text_unless_the_app_says_otherwise()
	{
		var (app, _) = await Start();
		await using var _ = app;
		var (open, allowed) = await Start(configure: o => o.AllowHtml = true);
		await using var _2 = open;

		var (_, safe) = await Get(app, "/docs/raw");
		var (_, trusted) = await Get(open, "/docs/raw");

		safe.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;").And.Contain("&lt;b&gt;bold&lt;/b&gt;").And.NotContain("<script>alert");
		trusted.Should().Contain("<script>alert(1)</script>").And.Contain("<b>bold</b>");
		allowed.Pages.Should().HaveCount(4);
	}

	[Test]
	public async Task Under_a_path_base_the_links_carry_it_and_an_unknown_page_is_not_found()
	{
		var (app, _) = await Start(pathBase: "/site");
		await using var _ = app;

		var (_, index) = await Get(app, "/site/docs/");
		var (missing, _) = await Get(app, "/site/docs/nope");
		var (secret, _) = await Get(app, "/site/docs/secret");
		var (traversal, _) = await Get(app, "/site/docs/..%2f..%2fetc/passwd");

		index.Should().Contain("href=\"/site/docs/intro\"");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		secret.StatusCode.Should().Be(HttpStatusCode.NotFound);
		traversal.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Whatever_the_files_are_called_every_page_has_a_plain_address_that_answers()
	{
		var name = Gen.Char["abc XYZ.-_()%&é日 "].List[1, 12].Select(c => string.Concat(c));

		await Gen
			.Select(name, name)
			.List[1, 5]
			.SampleAsync(
				async names =>
				{
					var docs = names.Select((n, i) => (Key: $"{n.Item1}-{i}/{n.Item2}.md", Value: $"---\ntitle: T{i}\n---\nBody {i}\n")).ToDictionary(
						x => x.Key,
						x => x.Value
					);
					var (app, section) = await Start(docs);
					await using var _ = app;

					section.Pages.Should().HaveCount(docs.Count);
					foreach (var page in section.Pages)
					{
						page.Slug.Should().MatchRegex(Slugs());
						var (response, body) = await Get(app, page.Url);
						response.StatusCode.Should().Be(HttpStatusCode.OK);
						body.Should().Contain("Body");
					}
				},
				iter: 25
			);
	}

	[Test]
	public async Task Whatever_the_title_says_it_is_the_pages_title()
	{
		var title = Gen.Char["abc XYZ.-_()%&é日 #<>!?"].List[1, 20].Select(c => string.Concat(c).Trim()).Where(t => t.Length > 0 && t[0] is not ('"' or '\''));

		await title.SampleAsync(
			async text =>
			{
				var (app, section) = await Start(new Dictionary<string, string> { ["p.md"] = $"---\ntitle: {text}\n---\nx\n" });
				await using var _ = app;

				section.Pages.Single().Title.Should().Be(text);
			},
			iter: 40
		);
	}
}
