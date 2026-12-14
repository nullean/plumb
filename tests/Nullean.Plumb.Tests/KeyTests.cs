using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class KeyTests
{
	private static async Task<string> Text(Host host, string path, string accept = "application/json")
	{
		using var response = await host.Send(HttpMethod.Get, path, accept);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task A_list_under_a_parent_is_that_parents()
	{
		await using var host = await Host.Start();

		var lines = await Text(host, "/baskets/7/lines");

		lines.Should().Contain("apple").And.NotContain("pear");
	}

	[Test]
	public async Task An_item_is_found_by_every_part_of_its_key()
	{
		await using var host = await Host.Start();

		var found = await Text(host, "/baskets/8/lines/1");
		using var missing = await host.Send(HttpMethod.Get, "/baskets/8/lines/2");

		found.Should().Contain("pear");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_new_record_goes_under_the_parent_in_the_path_whatever_it_says()
	{
		await using var host = await Host.Start();

		using var created = await host.Send(HttpMethod.Post, "/baskets/7/lines", body: """{"id":{"basket":8,"number":9},"sku":"fig"}""");

		created.StatusCode.Should().Be(HttpStatusCode.Created);
		created.Headers.Location!.ToString().Should().Be("/baskets/7/lines/2");
		host.Baskets.In(7).Select(l => l.Sku).Should().Contain("fig");
		host.Baskets.In(8).Should().ContainSingle();
	}

	[Test]
	public async Task Changes_and_actions_reach_the_item_in_the_path()
	{
		await using var host = await Host.Start();

		using var put = await host.Send(HttpMethod.Put, "/baskets/7/lines/1", body: """{"id":{"basket":8,"number":1},"sku":"plum"}""");
		using var doubled = await host.Send(HttpMethod.Post, "/baskets/7/lines/1/double", body: "{}");

		(put.StatusCode, doubled.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
		host.Baskets.Lines[new(7, 1)].Sku.Should().Be("plumplum");
		host.Baskets.Lines[new(8, 1)].Sku.Should().Be("pear");

		using var emptied = await host.Send(HttpMethod.Post, "/baskets/7/lines/empty", body: "{}");
		host.Baskets.Lines.Keys.Should().Equal(new LineKey(8, 1));
	}

	[Test]
	[Arguments("/baskets/x/lines")]
	[Arguments("/baskets/x/lines/1")]
	[Arguments("/baskets/7/lines/x")]
	public async Task A_path_that_is_not_a_key_is_a_404(string path)
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, path);

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task The_pages_of_a_child_link_within_its_parent()
	{
		await using var host = await Host.Start(prefix: "/app");

		var list = await Text(host, "/app/baskets/7/lines", "text/html");
		var show = await Text(host, "/app/baskets/7/lines/1", "text/html");
		var form = await Text(host, "/app/baskets/7/lines/new", "text/html");

		list
			.Should()
			.Contain("href=\"/app/baskets/7/lines/1\"")
			.And
			.Contain("href=\"/app/baskets/7/lines/new\"")
			.And
			.Contain("action=\"/app/baskets/7/lines/empty\"");
		show.Should().Contain("href=\"/app/baskets/7/lines/1/edit\"").And.Contain("action=\"/app/baskets/7/lines/1/double\"");
		form.Should().Contain("action=\"/app/baskets/7/lines\"").And.NotContain("name=\"Id");
	}

	[Test]
	public async Task A_form_creates_under_its_parent()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/baskets/7/lines", "/baskets/7/lines/new", ("Sku", "kiwi"));

		response.Headers.Location!.ToString().Should().Be("/baskets/7/lines/2");
	}

	[Test]
	public async Task A_key_of_two_values_without_a_parent_is_two_segments()
	{
		await using var host = await Host.Start();

		var locker = await Text(host, "/lockers/us/4");

		locker.Should().Contain("\"region\":\"us\"").And.Contain("\"number\":4");
	}

	[Test]
	public async Task A_child_with_a_key_of_one_value_reads_its_parent_from_the_request()
	{
		await using var host = await Host.Start();

		var reply = await Text(host, "/threads/3/replies/5");
		using var unparsable = await host.Send(HttpMethod.Get, "/threads/x/replies/5");

		reply.Should().Contain("in thread 3");
		unparsable.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public void The_typed_routes_take_the_parents()
	{
		BasketLineRoutes.List(7).Should().Be("/baskets/7/lines");
		BasketLineRoutes.New(7).Should().Be("/baskets/7/lines/new");
		BasketLineRoutes.Show(new LineKey(7, 2)).Should().Be("/baskets/7/lines/2");
		BasketLineRoutes.Double(new LineKey(7, 2)).Should().Be("/baskets/7/lines/2/double");
		BasketLineRoutes.Empty(7).Should().Be("/baskets/7/lines/empty");
		LockerRoutes.Show(new LockerKey("a b", 4)).Should().Be("/lockers/a%20b/4");
		ReplyRoutes.Show(3, 5).Should().Be("/threads/3/replies/5");
	}
}
