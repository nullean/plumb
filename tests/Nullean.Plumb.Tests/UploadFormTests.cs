using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>An upload that says <c>Form()</c> is offered on the item's page, and what a browser posts from it is accepted.</summary>
public sealed partial class UploadFormTests
{
	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	private static async Task<(string Html, string Token, string Cookie)> Page(Host host)
	{
		using var response = await host.Send(HttpMethod.Get, "/assets/1", "text/html");
		var html = await response.Content.ReadAsStringAsync();
		return (html, Token().Match(html).Groups[1].Value, response.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
	}

	private static async Task<HttpResponseMessage> Post(Host host, string cookie, MultipartFormDataContent content)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/assets/1/files") { Content = content };
		request.Headers.Accept.ParseAdd("text/html");
		request.Headers.Add("Cookie", cookie);
		return await host.Client.SendAsync(request);
	}

	[Test]
	public async Task The_page_offers_a_form_for_an_upload_that_asks_for_one_and_for_no_other()
	{
		await using var host = await Host.Start();

		var (html, token, _) = await Page(host);

		html.Should().Contain("<form class=\"upload\" method=\"post\" enctype=\"multipart/form-data\" action=\"/assets/1/files\">");
		html.Should().Contain("<input type=\"file\" name=\"file\" required>");
		html.Should().NotContain("/assets/1/raw");
		// the token comes first in the form, where an upload looks for it
		html.IndexOf("__RequestVerificationToken", StringComparison.Ordinal).Should().BeLessThan(html.IndexOf("type=\"file\"", StringComparison.Ordinal));
		token.Should().NotBeEmpty();
	}

	[Test]
	public async Task What_a_browser_posts_from_the_form_arrives_and_the_page_goes_on()
	{
		await using var host = await Host.Start();
		var (_, token, cookie) = await Page(host);
		var content = new MultipartFormDataContent
		{
			{ new StringContent(token), "__RequestVerificationToken" },
			{ new StringContent("hello"), "file", "note.txt" }
		};

		using var response = await Post(host, cookie, content);

		// back to the item, so the browser shows it and a reload does not post again
		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		response.Headers.Location!.ToString().Should().Be("/assets/1");
		host.Assets.Received.Should().Equal(("note.txt", "hello"));
	}

	[Test]
	public async Task A_post_from_another_site_without_the_token_is_refused_with_a_page()
	{
		await using var host = await Host.Start();
		var (_, _, cookie) = await Page(host);
		var content = new MultipartFormDataContent { { new StringContent("hello"), "file", "note.txt" } };

		using var response = await Post(host, cookie, content);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Assets.Received.Should().BeEmpty();
	}

	[Test]
	public async Task Whatever_the_file_is_called_and_holds_it_arrives_as_it_was_sent()
	{
		var names = Gen.Char["abcXYZ09-_ é日"].List[1, 12].Select(c => string.Concat(c).Trim() + ".txt");
		var text = Gen.Char["abc 日\n\"<>&"].List[0, 40].Select(c => string.Concat(c));

		await Gen.Select(names, text).SampleAsync(
			async t =>
			{
				await using var host = await Host.Start();
				var (_, token, cookie) = await Page(host);
				var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
				content.Add(new StringContent(t.Item2), "file", t.Item1);

				using var response = await Post(host, cookie, content);

				((int)response.StatusCode).Should().BeLessThan(400);
				host.Assets.Received.Should().HaveCount(1);
				host.Assets.Received[0].Content.Should().Be(t.Item2);
			},
			iter: 10
		);
	}
}
