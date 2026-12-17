using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A module over a record with no id of its own: a list, in every representation, and nothing to write.</summary>
public sealed class ListOnlyTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Get(Host host, string path, string accept)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_list_is_json_a_table_csv_and_markdown()
	{
		await using var host = await Host.Start();

		var (json, jsonBody) = await Get(host, "/hits", "application/json");
		var (html, page) = await Get(host, "/hits", "text/html");
		var (csv, csvBody) = await Get(host, "/hits", "text/csv");
		var (markdown, text) = await Get(host, "/hits", "text/markdown");

		json.StatusCode.Should().Be(HttpStatusCode.OK);
		jsonBody.Should().Be("[{\"title\":\"alpha\",\"score\":3},{\"title\":\"beta\",\"score\":9}]");
		page.Should().Contain("<td>alpha</td>").And.Contain("<td>9</td>").And.NotContain("href=\"/hits");
		csvBody.ReplaceLineEndings("\n").Should().Be("Title,Score\nalpha,3\nbeta,9\n");
		text.Should().Contain("| alpha | 3 |").And.NotContain("](");
		(html.StatusCode, csv.StatusCode, markdown.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK));
	}

	[Test]
	public async Task There_is_nothing_to_show_or_write()
	{
		await using var host = await Host.Start();

		var (item, _) = await Get(host, "/hits/1", "application/json");
		using var post = await host.Client.PostAsync("/hits", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
		using var put = await host.Client.PutAsync("/hits", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

		item.StatusCode.Should().Be(HttpStatusCode.NotFound);
		post.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
		put.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
	}
}
