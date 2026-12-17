using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>What a page says about itself, written from the item it shows and encoded wherever it lands.</summary>
public sealed partial class PageMetaTests
{
	private static async Task<string> Page(Host host)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/articles/1");
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task An_item_that_describes_itself_gives_its_page_a_title_and_head_tags()
	{
		await using var host = await Host.Start();
		host.Articles.Current = new Article
		{
			Id = 1,
			Headline = "Hello",
			Meta = new PageMeta
			{
				Title = "Hello, world",
				Description = "A first post.",
				Image = "https://example.test/hello.png",
				Canonical = "https://example.test/articles/1",
				Type = "article",
				NoIndex = true,
				JsonLd = "{\"@type\":\"Article\",\"headline\":\"Hello\"}"
			}
		};

		var html = await Page(host);

		html.Should().Contain("<title>Hello, world</title>");
		html.Should().Contain("<meta name=\"description\" content=\"A first post.\">");
		html.Should().Contain("<meta name=\"robots\" content=\"noindex\">");
		html.Should().Contain("<link rel=\"canonical\" href=\"https://example.test/articles/1\">");
		html.Should().Contain("<meta property=\"og:title\" content=\"Hello, world\">").And.Contain("<meta property=\"og:type\" content=\"article\">");
		html.Should().Contain("<meta property=\"og:image\" content=\"https://example.test/hello.png\">").And.Contain("summary_large_image");
		html.Should().Contain("<script type=\"application/ld+json\">{\"@type\":\"Article\",\"headline\":\"Hello\"}</script>");
	}

	[Test]
	public async Task An_item_without_meta_keeps_the_modules_title_and_adds_nothing()
	{
		await using var host = await Host.Start();
		host.Articles.Current = new Article { Id = 1, Headline = "Plain" };

		var html = await Page(host);

		html.Should().NotContain("og:title").And.NotContain("canonical").And.NotContain("ld+json").And.NotContain("noindex");
	}

	[Test]
	public async Task Json_does_not_carry_the_meta()
	{
		await using var host = await Host.Start();
		host.Articles.Current = new Article { Id = 1, Headline = "Plain", Meta = new PageMeta { Title = "x" } };

		using var response = await host.Send(HttpMethod.Get, "/articles/1");

		(await response.Content.ReadAsStringAsync()).Should().NotContain("Meta").And.NotContain("\"title\"");
	}

	[Test]
	public async Task A_json_ld_block_cannot_be_closed_from_inside()
	{
		await using var host = await Host.Start();
		host.Articles.Current = new Article { Id = 1, Meta = new PageMeta { JsonLd = "{\"name\":\"</script><script>alert(1)</script>\"}" } };

		var html = await Page(host);

		html.Should().NotContain("<script>alert").And.Contain("\\u003c/script>");
	}

	[GeneratedRegex("<meta name=\"description\" content=\"([^\"]*)\">")]
	private static partial Regex Description();

	[GeneratedRegex("<title>([^<]*)</title>")]
	private static partial Regex Title();

	[Test]
	public async Task Whatever_the_item_says_it_lands_as_text_in_the_title_and_the_attribute()
	{
		await using var host = await Host.Start();
		var text = Gen.String["ab <>&\"'é;=/"].Where(s => s.Trim().Length > 0);
		var failures = new List<string>();
		foreach (var says in Enumerable.Range(0, 40).Select(_ => text.Single()))
		{
			host.Articles.Current = new Article { Id = 1, Meta = new PageMeta { Title = says, Description = says } };
			var html = await Page(host);

			var description = WebUtility.HtmlDecode(Description().Match(html).Groups[1].Value);
			var title = WebUtility.HtmlDecode(Title().Match(html).Groups[1].Value);
			if (description != says || title != says)
				failures.Add($"{says} -> [{title}] [{description}]");
		}

		failures.Should().BeEmpty();
	}
}
