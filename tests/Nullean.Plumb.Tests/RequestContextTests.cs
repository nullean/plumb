using System.Net;
using System.Security.Claims;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class RequestContextTests
{
	private static async Task<HttpResponseMessage> Get(Host host, string path, string accept = "application/json", bool tenant = true)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		request.Headers.Add("X-User", "ada");
		if (tenant)
			request.Headers.Add("X-Tenant", "acme");
		request.Headers.Add("Cookie", "theme=dark");
		return await host.Client.SendAsync(request);
	}

	[Test]
	public async Task A_call_reads_headers_and_cookies_and_answers_with_its_own()
	{
		await using var host = await Host.Start();

		using var response = await Get(host, "/callers/1");

		response.Headers.GetValues("X-Seen-By").Should().Equal("ada acme dark");
		response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith("seen=yes"));
	}

	[Test]
	[Arguments("/callers")]
	[Arguments("/callers/1/mine")]
	[Arguments("/callers/1/later")]
	[Arguments("/callers/1/guarded")]
	public async Task Every_shape_of_call_sees_the_request(string path)
	{
		await using var host = await Host.Start();

		using var response = await Get(host, path);

		(await response.Content.ReadAsStringAsync()).Should().Contain("ada acme dark");
	}

	[Test]
	[Arguments("/buffereds")]
	[Arguments("/waiteds")]
	[Arguments("/streameds")]
	[Arguments("/trickleds")]
	public async Task Every_shape_of_list_sees_the_request(string path)
	{
		await using var host = await Host.Start();

		using var response = await Get(host, path);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.GetValues("X-Seen-By").Should().Equal("ada acme dark");
	}

	[Test]
	public async Task A_download_or_upload_can_be_refused_by_what_the_request_says()
	{
		await using var host = await Host.Start();

		using var download = await Get(host, "/callers/1/guarded", tenant: false);
		using var request = new HttpRequestMessage(HttpMethod.Post, "/callers/1/guarded-upload");
		request.Headers.Accept.ParseAdd("application/json");
		request.Content = new ByteArrayContent([1]);
		request.Content.Headers.ContentType = new("application/octet-stream");
		using var upload = await host.Client.SendAsync(request);

		(download.StatusCode, upload.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Conflict));
	}

	[Test]
	public void A_context_made_by_hand_starts_empty_and_keeps_what_is_written()
	{
		var context = new RequestContext(new ClaimsPrincipal(), TimeProvider.System, CancellationToken.None);

		context.Headers.Should().BeEmpty();
		context.Cookies.Should().BeEmpty();
		context.ResponseCookies.Append("seen", "yes");

		context.ResponseHeaders.SetCookie.ToString().Should().StartWith("seen=yes");
	}
}
