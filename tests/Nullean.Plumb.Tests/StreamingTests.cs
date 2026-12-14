using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public partial class StreamingTests
{
	[Test]
	public async Task Events_are_the_items_as_json()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/assets/events", "text/event-stream");
		var body = await response.Content.ReadAsStringAsync();

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
		body.ReplaceLineEndings("\n").Should().Be("data: {\"id\":1,\"name\":\"<b>\"}\n\ndata: {\"id\":2,\"name\":\"two\"}\n\n");
	}

	[Test]
	public async Task A_fragment_is_sent_encoded_as_html()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/feeds/events", "text/event-stream");
		var body = await response.Content.ReadAsStringAsync();

		body.ReplaceLineEndings("\n").Should().Be("data: <li>&lt;1&gt;</li>\n\ndata: <li>&lt;2&gt;</li>\n\n");
	}

	[Test]
	public async Task A_download_is_a_named_file_that_answers_ranges()
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/assets/1/content");
		request.Headers.Range = new RangeHeaderValue(2, 4);

		using var response = await host.Client.SendAsync(request);
		using var missing = await host.Send(HttpMethod.Get, "/assets/9/content", "*/*");

		response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
		(await response.Content.ReadAsStringAsync()).Should().Be("234");
		response.Content.Headers.ContentDisposition!.FileName.Should().Be("ten.txt");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_download_can_write_the_pipe_itself()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/assets/1/piped", "*/*");

		(await response.Content.ReadAsStringAsync()).Should().Be("piped");
		response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
	}

	private static async Task<HttpResponseMessage> Upload(Host host, string path, HttpContent content, string? token = null, string? cookie = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
		request.Headers.Accept.ParseAdd("application/json");
		if (token is not null)
			request.Headers.Add("RequestVerificationToken", token);
		if (cookie is not null)
			request.Headers.Add("Cookie", cookie);
		return await host.Client.SendAsync(request);
	}

	private static async Task<(string Token, string Cookie)> Token(Host host)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/assets/1");
		request.Headers.Accept.ParseAdd("text/html");
		// the default page only mints a token when it has a form; a confirmation page always does
		using var page = await host.Client.GetAsync("/widgets/new");
		var cookie = page.Headers.GetValues("Set-Cookie").First().Split(';')[0];
		return (FormToken().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value, cookie);
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex FormToken();

	private static ByteArrayContent Bytes(string text, string type)
	{
		var content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
		content.Headers.ContentType = new MediaTypeHeaderValue(type);
		return content;
	}

	private static MultipartFormDataContent Files(string? token, params (string Name, string Text)[] files)
	{
		var content = new MultipartFormDataContent();
		if (token is not null)
			content.Add(new StringContent(token), "__RequestVerificationToken");
		foreach (var (name, text) in files)
			content.Add(Bytes(text, "text/plain"), "file", name);
		return content;
	}

	[Test]
	public async Task A_body_that_needs_a_preflight_is_read_from_the_pipe()
	{
		await using var host = await Host.Start();

		using var response = await Upload(host, "/assets/1/raw", Bytes("abc", "application/octet-stream"));

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Assets.Received.Should().Equal(("raw", "abc"));
	}

	[Test]
	public async Task A_body_past_the_limit_is_a_413()
	{
		await using var host = await Host.Start();
		var unsized = new StreamContent(new MemoryStream(new byte[200]));
		unsized.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

		using var declared = await Upload(host, "/assets/1/raw", Bytes(new string('x', 65), "application/octet-stream"));
		using var counted = await Upload(host, "/assets/1/raw", unsized);

		(declared.StatusCode, counted.StatusCode).Should().Be((HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.RequestEntityTooLarge));
		host.Assets.Received.Should().BeEmpty();
	}

	[Test]
	public async Task Files_arrive_one_at_a_time_with_the_token_first_in_the_form()
	{
		await using var host = await Host.Start();
		var (token, cookie) = await Token(host);

		using var response = await Upload(host, "/assets/1/files", Files(token, ("a.txt", "first"), ("b.txt", "second")), cookie: cookie);

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Assets.Received.Should().Equal(("a.txt", "first"), ("b.txt", "second"));
	}

	[Test]
	public async Task Or_with_the_token_in_a_header()
	{
		await using var host = await Host.Start();
		var (token, cookie) = await Token(host);

		using var response = await Upload(host, "/assets/1/files", Files(null, ("a.txt", "first")), token, cookie);

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Assets.Received.Should().Equal(("a.txt", "first"));
	}

	[Test]
	[Arguments("none")]
	[Arguments("wrong")]
	[Arguments("last")]
	public async Task An_upload_a_form_on_another_site_could_send_is_refused(string how)
	{
		await using var host = await Host.Start();
		var (token, cookie) = await Token(host);
		var content = Files(how == "wrong" ? "nonsense" : null, ("a.txt", "first"));
		if (how == "last")
			content.Add(new StringContent(token), "__RequestVerificationToken");

		using var response = await Upload(host, "/assets/1/files", content, cookie: cookie);
		using var plain = await Upload(host, "/assets/1/raw", Bytes("abc", "text/plain"), cookie: cookie);

		(response.StatusCode, plain.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
		host.Assets.Received.Should().BeEmpty();
	}
}
