using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class ResourcePolicyTests
{
	private static async Task<HttpResponseMessage> Send(Host host, string method, string path, string? user, string accept = "application/json")
	{
		using var request = new HttpRequestMessage(new HttpMethod(method), path);
		request.Headers.Accept.ParseAdd(accept);
		if (user is not null)
			request.Headers.Add("X-User", user);
		if (method is "PUT" or "POST")
			request.Content = new StringContent("""{"text":"x"}""", System.Text.Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request);
	}

	[Test]
	[Arguments("GET", "/diaries/1", null)]
	[Arguments("PUT", "/diaries/1", "update")]
	[Arguments("DELETE", "/diaries/1", "delete")]
	[Arguments("POST", "/diaries/1/close", "close")]
	[Arguments("POST", "/diaries/1/annotate", "annotate")]
	[Arguments("GET", "/diaries/1/export", "export")]
	[Arguments("POST", "/diaries/1/attach", "attach")]
	public async Task Only_who_the_policy_allows_may(string method, string path, string? does)
	{
		await using var host = await Host.Start();

		using var anonymous = await Send(host, method, path, null);
		using var other = await Send(host, method, path, "bob");
		var refused = host.Diaries.Done.Count;
		using var author = await Send(host, method, path, "ada");

		(anonymous.StatusCode, other.StatusCode, refused).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, 0));
		author.IsSuccessStatusCode.Should().BeTrue();
		host.Diaries.Done.Should().Equal(does is null ? [] : [does]);
	}

	[Test]
	[Arguments("/diaries/1/edit")]
	[Arguments("/diaries/1/delete")]
	public async Task A_page_that_shows_the_item_is_refused_too(string path)
	{
		await using var host = await Host.Start();

		using var response = await Send(host, "GET", path, "bob", "text/html");

		response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		(await response.Content.ReadAsStringAsync()).Should().NotContain("Dear diary");
	}

	[Test]
	public async Task Someone_who_may_not_is_not_told_what_state_the_item_is_in()
	{
		await using var host = await Host.Start();

		using var other = await Send(host, "POST", "/diaries/2/close", "bob");
		using var author = await Send(host, "POST", "/diaries/2/close", "ada");

		(other.StatusCode, author.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Conflict));
	}

	[Test]
	[Arguments("GET", "/diaries/9/export")]
	[Arguments("POST", "/diaries/9/attach")]
	public async Task An_item_that_is_not_there_lets_nothing_through(string method, string path)
	{
		await using var host = await Host.Start();

		using var response = await Send(host, method, path, "bob");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		host.Diaries.Done.Should().BeEmpty();
	}

	[Test]
	[Arguments("ada", true)]
	[Arguments("bob", false)]
	public async Task A_page_offers_only_what_the_policy_allows(string user, bool offered)
	{
		await using var host = await Host.Start();

		using var response = await Send(host, "GET", "/blogs/1", user, "text/html");
		var page = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		page.Contains("/blogs/1/edit").Should().Be(offered);
		page.Contains("/blogs/1/delete").Should().Be(offered);
		page.Contains("/blogs/1/pin").Should().Be(offered);
	}
}
