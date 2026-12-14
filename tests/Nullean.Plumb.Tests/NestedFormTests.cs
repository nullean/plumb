using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class NestedFormTests
{
	private static async Task<string> Text(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await Text(response);
	}

	private static Task<HttpResponseMessage> Edit(Host host, params (string, string)[] fields) => host.Post("/orders/1", "/orders/1/edit", fields);

	[Test]
	public async Task A_form_names_nested_fields_and_rows_by_their_path()
	{
		await using var host = await Host.Start();

		var form = await Page(host, "/orders/1/edit");

		form
			.Should()
			.Contain("name=\"Ship.City\" aria-invalid=\"false\"")
			.And
			.Contain("name=\"Lines.Index\" value=\"1\"")
			.And
			.Contain("name=\"Lines[1].Sku\"")
			.And
			.Contain("value=\"B\"")
			.And
			.Contain("name=\"Tags[0]\"")
			.And
			.Contain("value=\"add:Lines\"")
			.And
			.Contain("value=\"remove:Lines:0\"")
			.And
			.NotContain("Source");
	}

	[Test]
	public async Task A_posted_form_becomes_nested_records_and_lists()
	{
		await using var host = await Host.Start();

		using var response = await host.Post(
			"/orders",
			"/orders/new",
			("Customer", "Grace"),
			("Ship.Street", "2 Side"),
			("Ship.City", "Leiden"),
			("Bill.Street", ""),
			("Bill.City", ""),
			("Lines.Index", ""),
			("Lines.Index", "n0"),
			("Lines[n0].Sku", "Z"),
			("Lines[n0].Count", "3"),
			("Tags.Index", ""),
			("Tags.Index", "n0"),
			("Tags.Index", "n1"),
			("Tags[n0]", "gift"),
			("Tags[n1]", "")
		);

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		var order = host.Orders.Stored;
		order.Ship.Should().Be(new Address { Street = "2 Side", City = "Leiden" });
		order.Bill.Should().BeNull();
		order.Lines.Should().Equal(new Line { Sku = "Z", Count = 3 });
		// a row left blank is not an item
		order.Tags.Should().Equal("gift");
	}

	[Test]
	public async Task A_row_keeps_what_the_form_does_not_show_when_another_is_removed_or_moved()
	{
		await using var host = await Host.Start();

		using var response = await Edit(host, ("Lines.Index", ""), ("Lines.Index", "1"), ("Lines.Index", "n0"), ("Lines[1].Sku", "B2"), ("Lines[n0].Sku", "C"));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Orders.Stored.Lines.Should().Equal(new Line { Sku = "B2", Count = 2, Source = new Uri("https://example.test/b") }, new Line { Sku = "C" });
		// not on the form, so left as it was
		host.Orders.Stored.Ship.City.Should().Be("Delft");
		host.Orders.Stored.Tags.Should().Equal("rush");
	}

	[Test]
	public async Task Removing_every_row_empties_the_list()
	{
		await using var host = await Host.Start();

		using var response = await Edit(host, ("Lines.Index", ""));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Orders.Stored.Lines.Should().BeEmpty();
	}

	[Test]
	public async Task The_row_buttons_show_the_form_again_and_save_nothing()
	{
		await using var host = await Host.Start();
		(string, string)[] rows = [("Lines.Index", ""), ("Lines.Index", "0"), ("Lines.Index", "1"), ("Lines[0].Sku", "A"), ("Lines[1].Sku", "B")];

		using var added = await Edit(host, [.. rows, ("_row", "add:Lines")]);
		using var removed = await Edit(host, [.. rows, ("_row", "remove:Lines:0")]);
		var (withThree, withOne) = (await Text(added), await Text(removed));

		added.StatusCode.Should().Be(HttpStatusCode.OK);
		withThree.Should().Contain("name=\"Lines[n2].Sku\"").And.Contain("name=\"Lines[1].Sku\"");
		removed.StatusCode.Should().Be(HttpStatusCode.OK);
		withOne.Should().NotContain("name=\"Lines[0].Sku\"").And.Contain("name=\"Lines[1].Sku\"");
		host.Orders.Saves.Should().Be(0);
	}

	[Test]
	public async Task An_error_in_a_row_is_beside_that_row_whatever_its_key()
	{
		await using var host = await Host.Start();

		// row 0 removed: the row keyed 1 is now the first, and Entities reports it as Lines[0]
		using var response = await Edit(host, ("Lines.Index", ""), ("Lines.Index", "1"), ("Lines[1].Sku", ""));
		var html = await Text(response);

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		html.Should().Contain("""id="lines-1-sku-error" class="field-error" role="alert">A line needs a SKU.</span>""");
		host.Orders.Saves.Should().Be(0);
	}

	[Test]
	public async Task A_value_in_a_row_that_cannot_be_parsed_is_reported_beside_it()
	{
		await using var host = await Host.Start();

		using var response = await Edit(host, ("Lines.Index", ""), ("Lines.Index", "1"), ("Lines[1].Sku", "B"), ("Lines[1].Count", "many"));
		var html = await Text(response);

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		html.Should().Contain("""id="lines-1-count-error" class="field-error" role="alert">That is not a valid value.</span>""");
	}

	[Test]
	public async Task The_default_pages_show_nested_values()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/orders/1");

		page.Should().Contain("<dd>1 Main, Delft</dd>").And.Contain("<dd>A, 1; B, 2</dd>").And.Contain("<dd>rush</dd>");
	}

	[Test]
	public async Task A_form_with_too_many_fields_is_refused_as_one()
	{
		await using var host = await Host.Start();

		using var response = await Edit(host, [.. Enumerable.Range(0, 1100).Select(i => ($"x{i}", "y"))]);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Orders.Saves.Should().Be(0);
	}
}
