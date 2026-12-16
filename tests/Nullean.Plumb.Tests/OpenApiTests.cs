using System.Net;
using System.Text.Json;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>What the OpenAPI document says of the modules here, and the POSTs a client can make from it.</summary>
public class OpenApiTests
{
	private static async Task<JsonElement> Document(string? also = null)
	{
		await using var host = await Host.Start(also: also);
		return JsonDocument.Parse(await host.Client.GetStringAsync("/openapi/v1.json")).RootElement.Clone();
	}

	private static JsonElement Operation(JsonElement document, string path, string method) =>
		document.GetProperty("paths").GetProperty(path).GetProperty(method);

	private static string[] Statuses(JsonElement operation) => [.. operation.GetProperty("responses").EnumerateObject().Select(r => r.Name)];

	private static JsonElement Schema(JsonElement operation, string status, string type = "application/json") =>
		operation.GetProperty("responses").GetProperty(status).GetProperty("content").GetProperty(type).GetProperty("schema");

	private static string Ref(JsonElement schema) => schema.GetProperty("$ref").GetString()!.Split('/')[^1];

	private static JsonElement Component(JsonElement document, string name) => document.GetProperty("components").GetProperty("schemas").GetProperty(name);

	private static string[] Ids(JsonElement document) =>
		[
			.. document
				.GetProperty("paths")
				.EnumerateObject()
				.SelectMany(p => p.Value.EnumerateObject())
				.SelectMany(o => o.Value.EnumerateObject().Where(m => m.Name == "operationId"))
				.Select(m => m.Value.GetString()!)
		];

	[Test]
	public async Task Every_operation_has_an_id_and_the_modules_own_name_wins()
	{
		// with HTML, where the same operation also answers a form's POST: the name may not be copied onto that
		var ids = Ids(await Document());

		ids
			.Should()
			.OnlyHaveUniqueItems()
			.And
			.Contain(["Widgets.List", "Widgets.Get", "Widgets.Create", "replaceWidget", "Widgets.Take", "Tags.Get", "Tags.Delete"]);
		ids.Should().NotContain("Widgets.Update");
	}

	[Test]
	public async Task A_streamed_list_is_an_array_though_the_app_never_names_the_list()
	{
		var document = await Document();

		var schema = Schema(Operation(document, "/readings", "get"), "200");

		schema.GetProperty("type").GetString().Should().Be("array");
		Ref(schema.GetProperty("items")).Should().Be("Reading");
	}

	[Test]
	public async Task Errors_are_problem_details_and_preconditions_appear_where_there_is_a_version()
	{
		var document = await Document();

		var update = Operation(document, "/memos/{id}", "put");
		var create = Operation(document, "/widgets", "post");

		Statuses(update).Should().BeEquivalentTo("200", "400", "404", "409", "412", "415", "428");
		Statuses(create).Should().BeEquivalentTo("201", "400", "409", "415");
		Statuses(Operation(document, "/memos/{id}", "delete")).Should().BeEquivalentTo("204", "400", "404", "409", "412", "428");
		Statuses(Operation(document, "/widgets/{id}", "get")).Should().BeEquivalentTo("200", "404");
		Ref(Schema(create, "400", "application/problem+json")).Should().Be("HttpValidationProblemDetails");
		Ref(Schema(create, "409", "application/problem+json")).Should().Be("ProblemDetails");
	}

	[Test]
	public async Task An_action_is_described_by_what_its_call_returns()
	{
		var document = await Document();

		var touch = Operation(document, "/widgets/{id}/touch", "post");
		var spoil = Operation(document, "/widgets/{id}/spoil", "post");
		var take = Operation(document, "/widgets/{id}/take", "post");

		Statuses(touch).Should().Contain("204").And.NotContain("200");
		Ref(Schema(spoil, "200")).Should().Be("Widget");
		Ref(Schema(take, "200")).Should().Be("Widget");
		// an upload that also takes the request
		Ref(Schema(Operation(document, "/callers/{id}/seen", "post"), "200")).Should().Be("Caller");
	}

	[Test]
	public async Task A_value_that_can_come_with_warnings_says_how_they_are_wrapped()
	{
		var document = await Document();

		var created = Schema(Operation(document, "/widgets", "post"), "201");

#if NET11_0_OR_GREATER
		created.GetProperty("anyOf").EnumerateArray().Select(Ref).Should().BeEquivalentTo("Widget", "NoticedOfWidget");
		var wrapper = Component(document, "NoticedOfWidget");
		wrapper.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo("value", "notices");
		Ref(wrapper.GetProperty("properties").GetProperty("value")).Should().Be("Widget");
		wrapper.GetProperty("properties").GetProperty("notices").GetProperty("type").GetString().Should().Be("array");
		Component(document, "Notice").GetProperty("properties").EnumerateObject().Select(p => p.Name)
			.Should()
			.BeEquivalentTo("member", "constraintId", "severity", "message");
#else
		// net10.0 has one shape per status
		Ref(created).Should().Be("Widget");
#endif
	}

	[Test]
	public async Task A_paged_list_says_its_shape_and_its_query()
	{
		var document = await Document();

		var list = Operation(document, "/books", "get");

		Ref(Schema(list, "200")).Should().Be("PagedOfBook");
		var page = Component(document, "PagedOfBook").GetProperty("properties");
		page.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("items", "next", "total");
		page.GetProperty("items").GetProperty("type").GetString().Should().Be("array");
		Ref(page.GetProperty("items").GetProperty("items")).Should().Be("Book");
		page.GetProperty("next").GetProperty("type").EnumerateArray().Select(t => t.GetString()).Should().BeEquivalentTo("null", "string");
		var query = list.GetProperty("parameters").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
		query.Keys.Should().BeEquivalentTo("q", "size", "cursor", "colour", "tag", "genre", "access", "shelf");
		query.Values.Should().OnlyContain(p => p.GetProperty("in").GetString() == "query" && !p.EnumerateObject().Any(m => m.Name == "required"));
		query["size"].GetProperty("schema").GetRawText().Should().Contain("int32");
		query["colour"].GetProperty("schema").GetRawText().Should().Contain("Colour");
		Component(document, "Colour").GetRawText().Should().Contain("Green");
		Component(document, "Shelf").GetRawText().Should().Contain("Front").And.Contain("Back");
		query["tag"].GetProperty("schema").GetRawText().Should().Contain("array");
		query["genre"].GetProperty("schema").GetRawText().Should().Contain("array");
		query["access"].GetProperty("schema").GetRawText().Should().Contain("Access");
		Statuses(list).Should().Contain("400");
	}

	[Test]
	public async Task A_module_mapped_twice_numbers_its_ids()
	{
		await using var host = await Host.Start(html: false, also: "/again");

		using var document = JsonDocument.Parse(await host.Client.GetStringAsync("/openapi/v1.json"));

		Ids(document.RootElement).Should().OnlyHaveUniqueItems().And.Contain(["Tags.Get", "Tags.Get2"]);
	}

	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public async Task A_client_posts_without_a_body_and_without_a_token(bool html)
	{
		await using var host = await Host.Start(html: html);

		using var response = await host.Send(HttpMethod.Post, "/widgets/1/touch");

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}

	[Test]
	[Arguments("Origin", "https://evil.example")]
	[Arguments("Origin", "null")]
	[Arguments("Sec-Fetch-Site", "cross-site")]
	[Arguments("Sec-Fetch-Site", "same-site")]
	public async Task A_page_needs_the_token_even_without_a_body(string header, string value)
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets/1/touch");
		request.Headers.Add(header, value);

		using var response = await host.Client.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	// what a script on the app's own page sends, as a generated TypeScript client does
	[Test]
	public async Task The_apps_own_page_posts_without_a_body_and_without_a_token()
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets/1/touch");
		request.Headers.Add("Origin", "http://localhost");
		request.Headers.Add("Sec-Fetch-Site", "same-origin");
		request.Headers.Accept.ParseAdd("application/json");

		using var response = await host.Client.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task A_body_with_no_content_type_still_needs_the_token(bool sameOrigin)
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets/1/touch") { Content = new ByteArrayContent("x"u8.ToArray()) };
		if (sameOrigin)
			request.Headers.Add("Sec-Fetch-Site", "same-origin");

		using var response = await host.Client.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task A_deprecated_operation_says_so_in_the_document_and_in_its_headers()
	{
		await using var host = await Host.Start();
		var document = JsonElement.Parse(await host.Client.GetStringAsync("/openapi/v1.json"));

		var delete = Operation(document, "/tags/{id}", "delete");
		var get = Operation(document, "/tags/{id}", "get");
		var deleted = await host.Client.DeleteAsync("/tags/1");
		var found = await host.Client.GetAsync("/tags/1");

#if NET11_0_OR_GREATER
		// net10.0's document generator does not read it
		delete.GetProperty("deprecated").GetBoolean().Should().BeTrue();
		get.TryGetProperty("deprecated", out _).Should().BeFalse();
#else
		_ = (delete, get);
#endif
		// RFC 9745: a date as seconds since the epoch; RFC 8594: an HTTP-date
		deleted.Headers.GetValues("Deprecation").Should().Equal("@1861920000");
		deleted.Headers.GetValues("Sunset").Should().Equal("Sun, 30 Jun 2030 23:59:59 GMT");
		deleted.Headers.GetValues("Link").Should().Equal("<https://example.com/tags-gone>; rel=\"deprecation\"");
		found.Headers.Contains("Deprecation").Should().BeFalse();
		found.Headers.Contains("Sunset").Should().BeFalse();
	}
}
