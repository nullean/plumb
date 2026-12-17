using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public partial class RoughEdgeTests
{
	[Test]
	public async Task A_warning_survives_the_redirect_and_shows_once()
	{
		await using var host = await Host.Start();

		using var posted = await host.Post("/widgets", "/widgets/new", ("Name", "Many"), ("Quantity", "500"));
		var cookie = posted.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("plumb.notices=", StringComparison.Ordinal)).Split(';')[0];
		using var first = await Get(host, posted.Headers.Location!.ToString(), cookie);
		var page = await first.Content.ReadAsStringAsync();

		posted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		page.Should().Contain("That is a lot of widgets.");
		// and the answer that showed it takes the cookie back
		first.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith("plumb.notices=;", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_cookie_nobody_signed_shows_nothing()
	{
		await using var host = await Host.Start();

		using var response = await Get(host, "/widgets", "plumb.notices=Forged");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().NotContain("Forged");
	}

	[Test]
	public async Task A_change_without_warnings_sets_no_cookie()
	{
		await using var host = await Host.Start();

		using var posted = await host.Post("/widgets", "/widgets/new", ("Name", "Few"), ("Quantity", "1"));

		posted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		(posted.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : []).Should().NotContain(
			c => c.StartsWith("plumb.notices", StringComparison.Ordinal)
		);
	}

	[Test]
	public async Task The_default_layout_tells_htmx_to_show_a_rejected_form()
	{
		await using var host = await Host.Start();

		using var response = await Get(host, "/widgets/new", null);
		var html = await response.Content.ReadAsStringAsync();

		var config = HtmxConfig().Match(html).Groups[1].Value;
		config.Should().Contain("""{"code":"422","swap":true}""");
		config.IndexOf("422", StringComparison.Ordinal).Should().BeLessThan(config.IndexOf("[45]..", StringComparison.Ordinal));
		html.Should().StartWith("<!DOCTYPE html>").And.EndWith("</body></html>").And.Contain("<main id=\"main\">");
	}

	[Test]
	public async Task Delete_asks_first()
	{
		await using var host = await Host.Start(json: false);

		using var confirm = await Get(host, "/tags/1/delete", null);
		using var show = await Get(host, "/tags/1", null);
		using var missing = await Get(host, "/tags/9/delete", null);
		var page = await confirm.Content.ReadAsStringAsync();

		(await show.Content.ReadAsStringAsync()).Should().Contain("popovertarget=\"plumb-delete\"").And.Contain("<div id=\"plumb-delete\" popover");
		confirm.StatusCode.Should().Be(HttpStatusCode.OK);
		page.Should().Contain("action=\"/tags/1/delete\"").And.Contain("href=\"/tags/1\"");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[GeneratedRegex("<meta name=\"htmx-config\" content='([^']*)'>")]
	private static partial Regex HtmxConfig();

	private static async Task<HttpResponseMessage> Get(Host host, string path, string? cookie)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		if (cookie is not null)
			request.Headers.Add("Cookie", cookie);
		return await host.Client.SendAsync(request);
	}
}
