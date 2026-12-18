using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A list's search form and the link to its next page.</summary>
public class SearchTests
{
	private static async Task<(HttpStatusCode Status, string Body)> Get(Host host, string path, params string[] headers)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		foreach (var name in headers)
			request.Headers.Add(name, "true");
		using var response = await host.Client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task A_list_is_searched_by_what_its_query_record_reads()
	{
		await using var host = await Host.Start(htmx: true);

		var (_, page) = await Get(host, "/books?Q=%3Cdune%3E&Colour=green");

		page.Should().Contain("<form class=\"search\" method=\"get\" action=\"/books\" role=\"search\" hx-get=\"/books\" hx-target=\"#plumb-results\"");
		page.Should().Contain("hx-push-url=\"true\"").And.Contain("<div id=\"plumb-results\">");
		page.Should().Contain("<input type=\"search\" id=\"search-q\" name=\"Q\" value=\"&lt;dune&gt;\" enterkeyhint=\"search\">");
		page.Should().Contain("<input type=\"number\" id=\"search-size\" name=\"Size\"").And.Contain("<select id=\"search-shelf\" name=\"Shelf\">");
		page.Should().Contain("<option value=\"Green\" selected>");
		page.Should().NotContain("name=\"Cursor\"").And.NotContain("name=\"Tag\"");
	}

	[Test]
	public async Task A_list_is_as_it_was_without_htmx()
	{
		await using var host = await Host.Start();

		var (_, page) = await Get(host, "/books");

		page.Should().NotContain("class=\"search\"").And.NotContain("plumb-results").And.NotContain(" hx-");
		page.Should().Contain("<p><a href=\"/books?cursor=2\" rel=\"next\">Next</a></p>");
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task The_next_page_is_a_link_in_the_last_row(bool infinite)
	{
		await using var host = await Host.Start(htmx: true, infinite: infinite);

		var (_, page) = await Get(host, "/books?Q=a");

		page.Should().Contain(
			"<tr data-plumb-more><td colspan=\"1\"><a href=\"/books?Q=a&amp;cursor=2\" rel=\"next\" hx-get=\"/books?Q=a&amp;cursor=2\" " +
				"hx-target=\"closest [data-plumb-more]\" hx-select=\"#plumb-results tbody &gt; tr\" hx-swap=\"outerHTML\""
		);
		page.Contains("hx-trigger=\"revealed, click\"", StringComparison.Ordinal).Should().Be(infinite);
		var (_, last) = await Get(host, "/books?Q=a&cursor=2", "HX-Request");
		last.Should().Contain("Ulysses").And.NotContain("data-plumb-more");
	}

	[Test]
	public async Task A_search_the_rules_refuse_replaces_nothing()
	{
		await using var host = await Host.Start(htmx: true);

		using var request = new HttpRequestMessage(HttpMethod.Get, "/books?Size=99");
		request.Headers.Accept.ParseAdd("text/html");
		request.Headers.Add("HX-Request", "true");
		request.Headers.Add("Plumb-Stay", "true");
		using var response = await host.Client.SendAsync(request);

		response.Headers.GetValues("HX-Reswap").Should().Equal("none");
		(await response.Content.ReadAsStringAsync()).Should().Contain("A page holds 1 to 10 books.");
	}

	[Test]
	public async Task A_page_htmx_has_to_fetch_again_from_history_is_a_whole_one()
	{
		await using var host = await Host.Start(htmx: true);

		var (_, fragment) = await Get(host, "/books?Q=a", "HX-Request");
		var (_, restored) = await Get(host, "/books?Q=a", "HX-Request", "HX-History-Restore-Request");

		fragment.Should().NotContain("<!DOCTYPE html>");
		restored.Should().StartWith("<!DOCTYPE html>");
	}
}
