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
}
