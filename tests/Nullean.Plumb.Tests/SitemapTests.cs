using System.Net;
using System.Xml.Linq;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>A sitemap built from the modules that opt in, and a robots file that points at it.</summary>
public sealed class SitemapTests
{
	private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

	private static async Task<WebApplication> Start(string? prefix = null, bool sitemap = true)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		var app = builder.Build();
		if (sitemap)
			_ = app.MapSitemap();
		_ = app.MapRobots("/admin", "/api");
		app.MapModules(prefix ?? "");
		await app.StartAsync();
		return app;
	}

	private static async Task<XDocument> Read(HttpResponseMessage response) => XDocument.Parse(await response.Content.ReadAsStringAsync());

	[Test]
	public async Task The_sitemap_lists_the_module_and_each_item_with_absolute_addresses_and_lastmod()
	{
		await using var app = await Start();
		var store = app.Services.GetRequiredService<ArticleStore>();
		store.Published.AddRange([new Article { Id = 3 }, new Article { Id = 7 }]);
		using var client = app.GetTestClient();
		client.BaseAddress = new Uri("https://example.test/base/");

		using var response = await client.GetAsync("/sitemap.xml");
		var urls = (await Read(response)).Root!.Elements(Ns + "url").ToArray();

		response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
		urls
			.Select(u => (string)u.Element(Ns + "loc")!)
			.Should()
			.Equal("https://example.test/articles", "https://example.test/articles/3", "https://example.test/articles/7");
		urls[0].Element(Ns + "lastmod").Should().BeNull();
		((string)urls[1].Element(Ns + "lastmod")!).Should().Be("2026-01-03T00:00:00Z");
	}

	[Test]
	public async Task A_module_mapped_under_a_prefix_is_listed_under_it()
	{
		await using var app = await Start("/site");
		app.Services.GetRequiredService<ArticleStore>().Published.Add(new Article { Id = 2 });
		using var client = app.GetTestClient();

		using var response = await client.GetAsync("/sitemap.xml");

		(await Read(response)).Descendants(Ns + "loc").Select(l => l.Value).Should().Contain("http://localhost/site/articles/2");
	}

	[Test]
	public async Task Robots_names_what_is_off_limits_and_where_the_sitemap_is()
	{
		await using var app = await Start();
		using var client = app.GetTestClient();

		using var response = await client.GetAsync("/robots.txt");
		var text = (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
		text.Should().Be("User-agent: *\nDisallow: /admin\nDisallow: /api\n\nSitemap: http://localhost/sitemap.xml\n");
	}

	[Test]
	public async Task Robots_has_no_sitemap_line_when_there_is_no_sitemap()
	{
		await using var app = await Start(sitemap: false);
		using var client = app.GetTestClient();

		using var response = await client.GetAsync("/robots.txt");

		(await response.Content.ReadAsStringAsync()).Should().NotContain("Sitemap:");
	}

	[Test]
	public async Task Whatever_the_items_the_sitemap_is_valid_xml_with_one_url_for_each_and_one_for_the_list()
	{
		await using var app = await Start();
		var store = app.Services.GetRequiredService<ArticleStore>();
		using var client = app.GetTestClient();
		var failures = new List<string>();
		foreach (var ids in Enumerable.Range(0, 25).Select(_ => Gen.Int[1, 5000].List[0, 30].Single()))
		{
			store.Published.Clear();
			store.Published.AddRange(ids.Select(id => new Article { Id = id }));

			using var response = await client.GetAsync("/sitemap.xml");
			var locs = (await Read(response)).Descendants(Ns + "loc").Select(l => l.Value).ToArray();

			var expected = ids.Select(id => $"http://localhost/articles/{id}").Prepend("http://localhost/articles").ToArray();
			if (!locs.SequenceEqual(expected))
				failures.Add($"[{string.Join(",", ids)}] -> {locs.Length}");
		}

		failures.Should().BeEmpty();
	}

	[Test]
	public async Task Nothing_is_served_unless_it_is_mapped()
	{
		await using var app = await Start(sitemap: false);
		using var client = app.GetTestClient();

		using var response = await client.GetAsync("/sitemap.xml");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}
}
