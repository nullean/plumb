using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>The list page offers a form that uploads a file of rows, and what a browser posts from it is imported.</summary>
public sealed partial class ImportFormTests
{
	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	private static async Task<(string Html, string Token, string Cookie)> Page(Host host)
	{
		using var response = await host.Send(HttpMethod.Get, "/crates", "text/html");
		var html = await response.Content.ReadAsStringAsync();
		return (html, Token().Match(html).Groups[1].Value, response.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
	}

	private static async Task<HttpResponseMessage> Post(
		Host host,
		string cookie,
		string? token,
		string? file,
		string fileName = "rows.csv",
		string path = "/crates/import"
	)
	{
		var content = new MultipartFormDataContent();
		if (token is not null)
			content.Add(new StringContent(token), "__RequestVerificationToken");
		if (file is not null)
		{
			var part = new ByteArrayContent(Encoding.UTF8.GetBytes(file));
			part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
			content.Add(part, "file", fileName);
		}
		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
		request.Headers.Accept.ParseAdd("text/html");
		request.Headers.Add("Cookie", cookie);
		return await host.Client.SendAsync(request);
	}

	[Test]
	public async Task The_list_page_offers_a_form_for_a_module_that_imports_and_for_no_other()
	{
		await using var host = await Host.Start();

		var (html, token, _) = await Page(host);
		using var other = await host.Send(HttpMethod.Get, "/widgets", "text/html");

		html.Should().Contain("action=\"/crates/import\"").And.Contain("enctype=\"multipart/form-data\"");
		html.Should().Contain("<input type=\"file\" name=\"file\"");
		html.IndexOf("__RequestVerificationToken", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("type=\"file\"", StringComparison.Ordinal));
		token.Should().NotBeEmpty();
		(await other.Content.ReadAsStringAsync()).Should().NotContain("/import");
	}

	[Test]
	public async Task A_posted_file_makes_its_rows_and_the_browser_goes_back_to_the_list_with_a_message()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);

		using var response = await Post(host, cookie, token, "name,weight\na,1\nb,2\n");

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		response.Headers.Location!.ToString().Should().Be("/crates");
		response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith("plumb.notices=", StringComparison.Ordinal));
		host.Crates.Items.Select(c => c.Name).Should().Equal("a", "b");
	}

	[Test]
	public async Task A_file_called_ndjson_is_read_as_lines_of_JSON()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);

		using var response = await Post(host, cookie, token, "{\"name\":\"a\"}\n{\"name\":\"b\"}\n", "rows.ndjson");

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Crates.Items.Select(c => c.Name).Should().Equal("a", "b");
	}

	[Test]
	public async Task A_file_with_a_bad_row_is_a_page_that_says_so_and_nothing_is_made()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);

		using var response = await Post(host, cookie, token, "name\na\n\n,\n");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		host.Crates.Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_post_without_the_token_or_without_a_file_makes_nothing()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);

		using var noToken = await Post(host, cookie, null, "name\na\n");
		using var noFile = await Post(host, cookie, token, null);

		noToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		noFile.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Crates.Items.Should().BeEmpty();
	}

	[Test]
	public async Task Whatever_the_file_holds_a_posted_form_is_answered_and_never_a_failure()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);

		await Gen.String[Gen.Char["abc,\"\n\r{}:é\0"], 0, 60].SampleAsync(
			async text =>
			{
				using var response = await Post(host, cookie, token, text);

				((int)response.StatusCode).Should().BeLessThan(500);
			},
			iter: 100,
			threads: 1
		);
	}
}
