using System.Net;
using System.Text.Json;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class ModuleTests
{
	private static async Task<JsonElement> Json(HttpResponseMessage response) =>
		JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

	[Test]
	public async Task Filters_run_from_every_module_to_the_one_operation()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Put, "/widgets/1", body: """{"name":"Renamed"}""");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.GetValues("X-Trace").Should().Equal("all", "module", "operation");
	}

	[Test]
	public async Task Nothing_acceptable_is_a_406_before_anything_runs()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Post, "/widgets", "application/xml", """{"name":"Never"}""");

		response.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		host.Widgets.Calls.Should().Be(0);
	}

	[Test]
	[Arguments("""{"name":""", "application/json", 400, "The body is not valid JSON.")]
	[Arguments("x", "text/plain", 415, "Unsupported media type.")]
	[Arguments("null", "application/json", 400, "The body is empty.")]
	public async Task A_body_that_cannot_be_read_is_a_problem(string body, string type, int status, string title)
	{
		await using var host = await Host.Start();

		// PUT: a POST that is not JSON is stopped by the antiforgery check first
		using var response = await host.Send(HttpMethod.Put, "/widgets/1", "application/json", body, type);

		((int)response.StatusCode).Should().Be(status);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await Json(response)).GetProperty("title").GetString().Should().Be(title);
		host.Widgets.Find(1)!.Name.Should().Be("First");
	}

	[Test]
	public async Task A_post_a_form_could_have_sent_needs_the_token_before_anything_else()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Post, "/widgets", "application/json", "name=x", "application/x-www-form-urlencoded");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Json(response)).GetProperty("title").GetString().Should().Be("That form was invalid or has expired.");
		host.Widgets.Calls.Should().Be(0);
	}

	[Test]
	[Arguments("""{"name":"x","quantity":"many"}""", "quantity", "The value has the wrong type.")]
	[Arguments("""{"name":"x","quantity":-1}""", "quantity", "A quantity is never negative.")]
	[Arguments("""{"name":""}""", "name", "A widget needs a name.")]
	public async Task A_wrong_value_is_keyed_by_the_name_the_client_sent(string body, string key, string message)
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Post, "/widgets", body: body);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Json(response)).GetProperty("errors").GetProperty(key)[0].GetString().Should().Be(message);
		host.Widgets.Calls.Should().Be(0);
	}

	[Test]
	public async Task A_warning_does_not_reject_and_comes_back_as_a_notice()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Post, "/widgets", body: """{"name":"Many","quantity":500}""");

		response.StatusCode.Should().Be(HttpStatusCode.Created);
		var json = await Json(response);
		json.GetProperty("value").GetProperty("quantity").GetInt32().Should().Be(500);
		json.GetProperty("notices")[0].GetProperty("constraintId").GetString().Should().Be("large");
	}

	[Test]
	public async Task A_failed_result_and_a_thrown_violation_are_both_a_400()
	{
		await using var host = await Host.Start();

		using var ok = await host.Send(HttpMethod.Post, "/widgets/1/take", body: "{}");
		using var failed = await host.Send(HttpMethod.Post, "/widgets/1/take", body: "{}");
		using var thrown = await host.Send(HttpMethod.Post, "/widgets/1/spoil", body: "{}");

		ok.StatusCode.Should().Be(HttpStatusCode.OK);
		failed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Json(failed)).GetProperty("errors").GetProperty("quantity")[0].GetString().Should().Be("A quantity is never negative.");
		thrown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task An_action_that_returns_nothing_is_a_204()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Post, "/widgets/1/touch", body: "{}");

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task A_replaced_handler_answers_in_both_representations_and_nothing_conventional_is_mapped_beside_it()
	{
		await using var host = await Host.Start();

		using var missing = await host.Send(HttpMethod.Delete, "/widgets/9", "application/json");
		using var removed = await host.Send(HttpMethod.Delete, "/widgets/1", "application/json");
		using var alias = await host.Send(HttpMethod.Post, "/widgets/1/delete", body: "{}");

		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
		alias.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_host_without_html_has_no_form_routes_and_answers_only_json()
	{
		await using var host = await Host.Start(html: false);

		using var page = await host.Send(HttpMethod.Get, "/widgets", "text/html");
		using var form = await host.Send(HttpMethod.Get, "/widgets/new", "application/json");

		page.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		// "new" is now just an id that does not parse
		form.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_host_without_json_answers_html_and_refuses_a_json_body()
	{
		await using var host = await Host.Start(json: false);

		using var client = await host.Send(HttpMethod.Get, "/widgets", "application/json");
		using var post = await host.Send(HttpMethod.Post, "/widgets", "text/html", """{"name":"x"}""");

		client.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		post.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
		host.Widgets.Calls.Should().Be(0);
	}

	[Test]
	public async Task A_form_is_parsed_into_every_kind_of_field()
	{
		await using var host = await Host.Start();

		using var response = await host.Post(
			"/widgets",
			"/widgets/new",
			("Name", "Typed"),
			("Quantity", "7"),
			("Colour", "Green"),
			("Due", "2030-01-02"),
			("Active", "false"),
			("Active", "true")
		);

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host
			.Widgets
			.Find(2)
			.Should()
			.Be(new Widget { Id = 2, Name = "Typed", Quantity = 7, Colour = Colour.Green, Due = new DateOnly(2030, 1, 2), Active = true });
	}

	[Test]
	public async Task A_field_a_form_did_not_send_keeps_its_value_on_an_edit()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/widgets/1", "/widgets/1/edit", ("Name", "Only the name"));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Widgets.Find(1).Should().Be(new Widget { Id = 1, Name = "Only the name", Quantity = 1 });
	}

	[Test]
	public async Task A_value_that_cannot_be_parsed_is_reported_beside_its_field()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/widgets", "/widgets/new", ("Name", "x"), ("Quantity", "lots"), ("Colour", "Purple"));
		var html = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		html.Should().Contain("""id="quantity-error" class="field-error" role="alert">That is not a valid value.</span>""");
		html.Should().Contain("""id="colour-error" class="field-error" role="alert">That is not a valid value.</span>""");
		host.Widgets.Calls.Should().Be(0);
	}

	[Test]
	public async Task What_a_user_typed_is_encoded_on_the_page()
	{
		await using var host = await Host.Start();
		using var _ = await host.Send(HttpMethod.Put, "/widgets/1", body: """{"name":"<script>\"x\""}""");

		using var page = await host.Send(HttpMethod.Get, "/widgets/1", "text/html");
		var html = await page.Content.ReadAsStringAsync();

		html.Should().NotContain("<script>").And.Contain("&lt;script&gt;");
	}

	[Test]
	[Arguments("true", null, false)]
	[Arguments("true", "true", true)]
	[Arguments(null, null, true)]
	public async Task Htmx_gets_the_fragment_unless_it_is_boosting_a_whole_page(string? htmx, string? boosted, bool wholePage)
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/widgets");
		if (htmx is not null)
			request.Headers.Add("HX-Request", htmx);
		if (boosted is not null)
			request.Headers.Add("HX-Boosted", boosted);

		using var response = await host.Client.SendAsync(request);
		var html = await response.Content.ReadAsStringAsync();

		html.Contains("<!DOCTYPE html>").Should().Be(wholePage);
		response.Headers.Vary.Should().Contain("HX-Request").And.Contain("Accept");
	}

	[Test]
	public async Task A_prefix_moves_the_routes_the_links_and_the_redirects()
	{
		await using var host = await Host.Start(prefix: "/shop");

		using var list = await host.Send(HttpMethod.Get, "/shop/widgets", "text/html");
		using var route = await host.Send(HttpMethod.Get, "/shop/widgets/where");
		using var created = await host.Send(HttpMethod.Post, "/shop/widgets", body: """{"name":"x"}""");

		(await list.Content.ReadAsStringAsync()).Should().Contain("href=\"/shop/widgets/1\"");
		created.Headers.Location!.OriginalString.Should().Be("/shop/widgets/2");
		// the typed route, asked from inside a request
		(await route.Content.ReadAsStringAsync()).Should().Be("/shop/widgets/2");
	}
}
