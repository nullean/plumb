using System.Net;
using System.Text.Json;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A list's sort, its page size and total, and the Link header.</summary>
public class ListControlTests
{
	private static async Task<(HttpResponseMessage Response, JsonElement Body)> Get(Host host, string path)
	{
		var response = await host.Client.GetAsync(path);
		var text = await response.Content.ReadAsStringAsync();
		return (response, JsonDocument.Parse(text).RootElement);
	}

	private static string[] Names(JsonElement body) => [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!)];

	[Test]
	public async Task A_list_is_sorted_by_the_fields_asked_for()
	{
		await using var host = await Host.Start(html: false);

		var (_, body) = await Get(host, "/pebbles?sort=-weight,name&limit=5");

		Names(body).Should().Equal("quartz", "basalt", "flint", "onyx", "jade");
		host.Pebbles.Asked!.Sort.Fields.Select(f => (f.Field, f.Descending)).Should().Equal((PebbleField.Weight, true), (PebbleField.Name, false));
	}

	[Test]
	public async Task A_list_keeps_the_order_the_query_record_starts_with()
	{
		await using var host = await Host.Start(html: false);

		var (_, body) = await Get(host, "/pebbles");

		Names(body).Should().Equal("agate", "basalt", "flint");
		host.Pebbles.Asked!.Sort.ToString().Should().Be("name");
	}

	[Test]
	[Arguments("sort=colour")]
	[Arguments("sort=name,name")]
	[Arguments("sort=name,,weight")]
	[Arguments("sort=0")]
	[Arguments("sort=1")]
	public async Task A_field_that_is_not_in_the_whitelist_is_a_problem(string query)
	{
		await using var host = await Host.Start(html: false);

		var (response, body) = await Get(host, "/pebbles?" + query);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		body.GetProperty("errors").GetProperty("sort")[0].GetString().Should().Contain("name, weight");
		host.Pebbles.Asked.Should().BeNull();
	}

	[Test]
	[Arguments("limit=6")]
	[Arguments("limit=0")]
	[Arguments("limit=-1")]
	[Arguments("limit=many")]
	public async Task A_limit_over_the_maximum_is_a_problem(string query)
	{
		await using var host = await Host.Start(html: false);

		var (response, body) = await Get(host, "/pebbles?" + query);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		body.GetProperty("errors").GetProperty("limit").EnumerateArray().Select(m => m.GetString()).Should().Contain(m => m.Contains("1 to 5"));
	}

	[Test]
	public async Task A_total_is_there_when_asked_for_and_absent_otherwise()
	{
		await using var host = await Host.Start(html: false);

		var (_, without) = await Get(host, "/pebbles");
		var (_, with) = await Get(host, "/pebbles?total=true");

		without.EnumerateObject().Select(p => p.Name).Should().Equal("items", "next");
		with.GetProperty("total").GetInt64().Should().Be(7);
		with.GetProperty("next").GetString().Should().Be("3");
	}

	[Test]
	public async Task The_link_header_names_the_pages_around_this_one()
	{
		await using var host = await Host.Start(html: false);

		var (first, _) = await Get(host, "/pebbles?sort=-weight&limit=3");
		var (second, _) = await Get(host, "/pebbles?sort=-weight&limit=3&cursor=3");
		var (third, _) = await Get(host, "/pebbles?sort=-weight&limit=3&cursor=6");

		first.Headers.GetValues("Link").Should().Equal("</pebbles?sort=-weight&limit=3&cursor=3>; rel=\"next\"");
		second
			.Headers
			.GetValues("Link")
			.Should()
			.Equal("</pebbles?sort=-weight&limit=3&cursor=3>; rel=\"next\"".Replace("cursor=3", "cursor=6") + ", </pebbles?sort=-weight&limit=3>; rel=\"prev\"");
		third.Headers.GetValues("Link").Should().Equal("</pebbles?sort=-weight&limit=3&cursor=3>; rel=\"prev\"");
	}

	[Test]
	public async Task A_list_without_a_next_page_sends_no_link()
	{
		await using var host = await Host.Start(html: false);

		var (response, _) = await Get(host, "/books?cursor=2");

		response.Headers.Contains("Link").Should().BeFalse();
	}

	[Test]
	public async Task A_client_sends_the_order_and_reads_the_total()
	{
		await using var host = await Host.Start(html: false);
		var pebbles = new PebbleClient(host.Client, TestJson.Default.Options);

		var page = await pebbles.ListAsync(new PebbleQuery { Sort = Sort<PebbleField>.By(new SortField<PebbleField>(PebbleField.Weight, true)), Total = true });

		page.Items.Select(p => p.Name).Should().Equal("quartz", "basalt", "flint");
		page.Total.Should().Be(7);
		page.Next.Should().Be("3");
	}

	[Test]
	public async Task The_search_form_keeps_the_order_and_the_size_as_hidden_fields()
	{
		await using var host = await Host.Start(htmx: true);
		using var request = new HttpRequestMessage(HttpMethod.Get, "/pebbles?sort=-weight&limit=2");
		request.Headers.Accept.ParseAdd("text/html");

		using var response = await host.Client.SendAsync(request);
		var page = await response.Content.ReadAsStringAsync();

		page.Should().Contain("<input type=\"hidden\" name=\"Sort\" value=\"-weight\">").And.Contain("<input type=\"hidden\" name=\"Limit\" value=\"2\">");
		page.Should().NotContain("id=\"search-sort\"").And.NotContain("id=\"search-total\"");
	}

	[Test]
	public async Task The_description_lists_the_controls_and_the_total()
	{
		await using var host = await Host.Start(html: false);

		using var document = JsonDocument.Parse(await host.Client.GetStringAsync("/openapi/v1.json"));
		var list = document.RootElement.GetProperty("paths").GetProperty("/pebbles").GetProperty("get");

		list
			.GetProperty("parameters")
			.EnumerateArray()
			.Select(p => p.GetProperty("name").GetString())
			.Should()
			.BeEquivalentTo("q", "sort", "limit", "total", "cursor");
		document
			.RootElement
			.GetProperty("components")
			.GetProperty("schemas")
			.GetProperty("PagedOfPebble")
			.GetProperty("properties")
			.GetProperty("total")
			.GetRawText()
			.Should()
			.Contain("integer");
	}

	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task A_column_header_sorts_by_its_field_and_says_which_way_it_is_sorted()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/pebbles?limit=2&total=true&cursor=2&sort=name");

		// the order now is name, so its link turns it round; the other column starts ascending; the cursor and the other parameters are as they were
		page.Should().Contain(
			"<th scope=\"col\" aria-sort=\"ascending\"><a href=\"/pebbles?limit=2&amp;total=true&amp;sort=-name\" class=\"sort\">Name<span aria-hidden=\"true\"> &#9650;</span></a></th>"
		);
		page.Should().Contain("<th scope=\"col\"><a href=\"/pebbles?limit=2&amp;total=true&amp;sort=weight\" class=\"sort\">Weight</a></th>");
		page.Should().NotContain(" hx-");
		var descending = await Page(host, "/pebbles?sort=-weight,name");
		descending.Should().Contain(
			"aria-sort=\"descending\"><a href=\"/pebbles?sort=weight\" class=\"sort\">Weight<span aria-hidden=\"true\"> &#9660;</span>"
		);
		descending.Should().Contain("<th scope=\"col\"><a href=\"/pebbles?sort=name\" class=\"sort\">Name</a></th>");
		descending.Should().NotContain("aria-sort=\"ascending\"");
	}

	[Test]
	public async Task A_column_that_the_list_cannot_sort_by_is_a_plain_header()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/books");

		page.Should().Contain("<th scope=\"col\">Title</th>").And.NotContain("aria-sort").And.NotContain("class=\"sort\"");
	}

	[Test]
	public async Task A_service_that_can_reach_a_page_by_number_gets_a_numbered_pager()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/pebbles?sort=-weight&limit=2&total=true&cursor=2");

		page.Should().Contain("<span class=\"total\">7 in all</span>");
		page.Should().Contain("<a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true\" rel=\"prev\">Previous</a>");
		page.Should().Contain("<a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true\">1</a>").And.Contain("<span aria-current=\"page\">2</span>");
		page.Should().Contain("<a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true&amp;cursor=4\">3</a>");
		page.Should().Contain("<a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true&amp;cursor=6\">4</a>");
		page.Should().Contain("<a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true&amp;cursor=4\" rel=\"next\">Next</a>");
		// the pager is the way forward, so there is no second one
		page.Should().NotContain("<p><a href=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true&amp;cursor=4\" rel=\"next\">Next</a></p>");
	}

	[Test]
	public async Task A_long_list_of_pages_is_cut_short_with_gaps()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/pebbles?limit=1&total=true&cursor=3");

		// page 4 of 7: the window of two either side reaches both ends, so nothing is left out
		page.Should().NotContain("&hellip;");
		var far = await Page(host, "/pebbles?limit=1&total=true&cursor=0");
		far.Should().Contain("<span aria-current=\"page\">1</span>").And.Contain(">3</a>").And.Contain(">7</a>").And.NotContain(">4</a>");
		far.Should().Contain("<span aria-hidden=\"true\">&hellip;</span>");
	}

	[Test]
	public async Task A_total_without_a_way_to_a_page_is_shown_and_load_more_stays()
	{
		await using var host = await Host.Start(htmx: true, infinite: true);

		var page = await Page(host, "/pebbles?q=keyset&limit=2&total=true&cursor=2");

		page.Should().Contain("<span class=\"total\">7 in all</span>");
		// the service said where the page before starts, so that is the one link back
		page.Should().Contain("rel=\"prev\"").And.Contain(">Previous</a>").And.NotContain("aria-current");
		page.Should().Contain("data-plumb-more").And.Contain("hx-trigger=\"revealed, click\"");
	}

	[Test]
	public async Task A_list_that_was_not_counted_has_no_pager_and_keeps_its_way_forward()
	{
		await using var host = await Host.Start();
		await using var enhanced = await Host.Start(htmx: true, infinite: true);

		var page = await Page(host, "/pebbles?limit=2");
		var infinite = await Page(enhanced, "/pebbles?limit=2");

		page.Should().NotContain("class=\"pager\"").And.Contain("rel=\"next\">Next</a></p>");
		infinite.Should().NotContain("class=\"pager\"").And.Contain("data-plumb-more").And.Contain("hx-trigger=\"revealed, click\"");
	}

	[Test]
	public async Task With_htmx_the_headers_and_pages_swap_the_results_and_the_search_keeps_up()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/pebbles?sort=-weight&limit=2&total=true");

		page.Should().Contain(
			"<a href=\"/pebbles?limit=2&amp;total=true&amp;sort=name\" class=\"sort\" hx-get=\"/pebbles?limit=2&amp;total=true&amp;sort=name\" " +
				"hx-target=\"#plumb-results\" hx-select=\"#plumb-results\" hx-swap=\"outerHTML\" hx-push-url=\"true\" hx-select-oob=\"#plumb-shown\""
		);
		page.Should().Contain("hx-get=\"/pebbles?sort=-weight&amp;limit=2&amp;total=true&amp;cursor=2\"");
		// the hidden fields are one element the links also swap, or a search after a click would sort by the old order
		page.Should().Contain("<span id=\"plumb-shown\"><input type=\"hidden\" name=\"Sort\" value=\"-weight\">");
		page.IndexOf("class=\"pager\"", StringComparison.Ordinal).Should().BeGreaterThan(page.IndexOf("id=\"plumb-results\"", StringComparison.Ordinal));
	}
}
