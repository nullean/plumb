using System.Net;
using System.Text.Json;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class ListTests
{
	private static async Task<JsonElement> Json(HttpResponseMessage response) =>
		JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

	[Test]
	public async Task The_query_string_fills_the_record()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/books?q=ma&SIZE=3&colour=green&tag=a&tag=b");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		var asked = host.Books.Asked!;
		(asked.Q, asked.Size, asked.Colour, asked.Cursor).Should().Be(("ma", 3, Colour.Green, null));
		asked.Tag.Should().Equal("a", "b");
	}

	[Test]
	public async Task A_missing_query_keeps_the_records_defaults()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/books");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		host.Books.Asked!.Size.Should().Be(2);
		host.Books.Asked.Tag.Should().BeEmpty();
	}

	[Test]
	[Arguments("/books?size=many", "size", "That is not a valid value.")]
	[Arguments("/books?size=50", "size", "A page holds 1 to 10 books.")]
	[Arguments("/books?colour=purple", "colour", "That is not a valid value.")]
	public async Task A_query_that_breaks_a_rule_is_a_400_and_asks_nothing(string path, string key, string message)
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, path);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		var errors = (await Json(response)).GetProperty("errors");
		errors.EnumerateObject().Single().Name.Should().BeEquivalentTo(key);
		errors.EnumerateObject().Single().Value[0].GetString().Should().Be(message);
		host.Books.Asked.Should().BeNull();
	}

	[Test]
	public async Task A_paged_list_says_what_comes_next_until_nothing_does()
	{
		await using var host = await Host.Start();

		using var first = await host.Send(HttpMethod.Get, "/books");
		using var last = await host.Send(HttpMethod.Get, "/books?cursor=2");
		var (one, two) = (await Json(first), await Json(last));

		one.GetProperty("items").GetArrayLength().Should().Be(2);
		one.GetProperty("next").GetString().Should().Be("2");
		two.GetProperty("items")[0].GetProperty("title").GetString().Should().Be("Ulysses");
		two.GetProperty("next").ValueKind.Should().Be(JsonValueKind.Null);
	}

	[Test]
	public async Task A_page_links_to_the_next_with_the_rest_of_the_query()
	{
		await using var host = await Host.Start(prefix: "/app");

		using var response = await host.Send(HttpMethod.Get, "/app/books?q=a+b&cursor=0", "text/html");
		var html = await response.Content.ReadAsStringAsync();

		html.Should().Contain("<a href=\"/app/books?q=a%20b&amp;cursor=2\" rel=\"next\">Next</a>");
	}

	[Test]
	public async Task A_streamed_list_sends_each_item_as_it_arrives()
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/readings");
		request.Headers.Accept.ParseAdd("application/json");
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

		using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
		await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
		var buffer = new byte[256];
		var read = await body.ReadAsync(buffer, limit.Token);
		var first = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
		host.Books.Release.SetResult();
		using var rest = new StreamReader(body);
		var all = first + await rest.ReadToEndAsync(limit.Token);

		first.Should().Be("""[{"id":1}""");
		all.Should().Be("""[{"id":1},{"id":2}]""");
	}

	[Test]
	public async Task A_streamed_list_is_a_whole_page_in_html()
	{
		await using var host = await Host.Start();
		host.Books.Release.SetResult();

		using var response = await host.Send(HttpMethod.Get, "/readings", "text/html");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().Contain("<h1>Readings</h1>");
	}

	[Test]
	public async Task A_call_is_told_who_is_asking()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/books/1");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		host.Books.By.Should().Be("nobody");
	}
}
