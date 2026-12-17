using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary><c>Accept: text/markdown</c>: a show page and a list as text an agent or a terminal reads, from the field information of the HTML pages.</summary>
public sealed class MarkdownTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Ask(
		Host host,
		string path,
		string accept = "text/markdown",
		HttpMethod? method = null,
		string? json = null
	)
	{
		using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		if (json is not null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		var response = await host.Client.SendAsync(request);
		return (response, (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n"));
	}

	[Test]
	public async Task An_item_is_a_heading_and_a_line_for_each_field()
	{
		await using var host = await Host.Start();

		var (response, body) = await Ask(host, "/widgets/1");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.ToString().Should().Be("text/markdown; charset=utf-8");
		response.Headers.Vary.Should().Contain("Accept");
		body.Should().StartWith("# First\n\n").And.Contain("- **Name:** First\n").And.Contain("- **Quantity:** 1\n");
	}

	[Test]
	public async Task A_list_is_a_table_whose_first_column_links_to_the_item()
	{
		await using var host = await Host.Start();

		var (_, body) = await Ask(host, "/widgets");

		body.Should().StartWith("# Widget").And.Contain("| Name |").And.Contain("| --- |").And.Contain("| [First](/widgets/1) |");
	}

	[Test]
	public async Task A_browser_and_a_bare_star_still_get_html_and_json()
	{
		await using var host = await Host.Start();

		var (page, html) = await Ask(host, "/widgets/1", "text/html,application/xhtml+xml,*/*;q=0.8");
		var (any, _) = await Ask(host, "/widgets/1", "*/*");

		page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		page.Headers.GetValues("Link").Should().Contain("</widgets/1>; rel=\"alternate\"; type=\"text/markdown\"");
		html.Should().Contain("<html");
		// what a bare */* got before markdown was offered
		any.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
	}

	[Test]
	public async Task A_write_asked_for_in_markdown_is_answered_as_json_would_answer_it()
	{
		await using var host = await Host.Start();

		var (created, body) = await Ask(host, "/widgets", method: HttpMethod.Post, json: "{\"name\":\"gear\"}");
		var (refused, problem) = await Ask(host, "/widgets", method: HttpMethod.Post, json: "{\"name\":\"\"}");
		var (missing, _) = await Ask(host, "/widgets/99");

		created.StatusCode.Should().Be(HttpStatusCode.Created);
		body.Should().Contain("\"name\":\"gear\"");
		refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		problem.Should().Contain("\"errors\"");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Whatever_a_value_says_it_stays_on_its_line_and_none_of_it_is_markup()
	{
		await using var host = await Host.Start();
		var text = Gen.String["ab |*_`[]<>#!\\\n\r"].List[0, 4].Select(parts => "x" + string.Concat(parts));
		foreach (var value in Enumerable.Range(0, 60).Select(_ => text.Single()))
		{
			var json = System.Text.Json.JsonSerializer.Serialize(new { name = value });
			var (created, made) = await Ask(host, "/widgets", "application/json", HttpMethod.Post, json);
			created.StatusCode.Should().Be(HttpStatusCode.Created);
			var id = System.Text.Json.JsonDocument.Parse(made).RootElement.GetProperty("id").GetInt32();

			var (_, shown) = await Ask(host, $"/widgets/{id}");
			var (_, listed) = await Ask(host, "/widgets");

			var line = shown.Split('\n').Single(l => l.StartsWith("- **Name:** ", StringComparison.Ordinal));
			var row = listed.Split('\n').Single(l => l.Contains($"]({"/widgets/" + id})", StringComparison.Ordinal));
			foreach (var c in new[] { '*', '[', '<', '|' })
			{
				Unescaped(line["- **Name:** ".Length..], c).Should().BeEmpty();
			}
			// the pipes of a row are its own: one before each of the four columns and one after the last
			Unescaped(row, '|').Length.Should().Be(5);
			shown.Split('\n').Count(l => l.StartsWith("# ", StringComparison.Ordinal)).Should().Be(1);
		}
	}

	private static string Unescaped(string value, char c)
	{
		var found = new StringBuilder();
		for (var i = 0; i < value.Length; i++)
		{
			if (value[i] == '\\')
				i++;
			else if (value[i] == c)
				_ = found.Append(c);
		}
		return found.ToString();
	}
}
