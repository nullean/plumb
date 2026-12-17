using System.Net;
using System.Xml.Linq;
using AwesomeAssertions;
using CsCheck;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A list that says how is an Atom feed too: a reader subscribes to a route that already exists.</summary>
public sealed class AtomTests
{
	private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

	private static async Task<(HttpResponseMessage Response, string Body)> Ask(Host host, string path, string accept = "application/atom+xml")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task A_list_is_a_feed_with_an_entry_linked_to_each_item()
	{
		await using var host = await Host.Start();
		host
			.Articles
			.Published
			.AddRange([
				new Article { Id = 3, Headline = "Third" },
				new Article { Id = 9, Headline = "Ninth", Meta = new PageMeta { Description = "About nine" } }
			]);

		var (response, body) = await Ask(host, "/articles");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/atom+xml");
		response.Headers.Vary.Should().Contain("Accept");
		var feed = XDocument.Parse(body).Root!;
		feed.Element(Atom + "title")!.Value.Should().Be("Articles");
		feed.Element(Atom + "updated")!.Value.Should().Be("2026-01-09T00:00:00Z");
		feed.Elements(Atom + "entry").Select(e => e.Element(Atom + "title")!.Value).Should().Equal("Third", "Ninth");
		feed
			.Elements(Atom + "entry")
			.Select(e => e.Element(Atom + "link")!.Attribute("href")!.Value)
			.Should()
			.Equal("http://localhost/articles/3", "http://localhost/articles/9");
		feed.Elements(Atom + "entry").Last().Element(Atom + "summary")!.Value.Should().Be("About nine");
	}

	[Test]
	public async Task A_list_with_no_feed_or_a_write_is_answered_as_json_would()
	{
		await using var host = await Host.Start();

		var (list, _) = await Ask(host, "/widgets");
		var (missing, _) = await Ask(host, "/articles/99");

		list.StatusCode.Should().Be(HttpStatusCode.OK);
		list.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_browser_still_gets_a_page()
	{
		await using var host = await Host.Start();

		var (response, _) = await Ask(host, "/articles", "text/html,*/*;q=0.8");

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
	}

	[Test]
	public async Task Whatever_a_headline_says_the_feed_is_well_formed_and_gives_it_back()
	{
		await using var host = await Host.Start();
		var headline = Gen.Char["ab <>&\"'\u0001\u0008\t\n é"].List[1, 20].Select(c => "x" + string.Concat(c));
		foreach (var value in Enumerable.Range(0, 80).Select(_ => headline.Single()))
		{
			host.Articles.Published.Clear();
			host.Articles.Published.Add(new Article { Id = 1, Headline = value });

			var (_, body) = await Ask(host, "/articles");

			var title = XDocument.Parse(body).Root!.Element(Atom + "entry")!.Element(Atom + "title")!.Value;
			title.Should().Be(string.Concat(value.Where(c => c is '\t' or '\n' or '\r' or >= ' ')).Replace("\r\n", "\n"));
		}
	}
}
