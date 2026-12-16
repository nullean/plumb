using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A button that acts where it is, without leaving the page.</summary>
public class InPlaceTests
{
	private static async Task<string> Page(Host host, string path, params (string Name, string Value)[] headers)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		foreach (var (name, value) in headers)
			request.Headers.Add(name, value);
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	// what htmx sends for a button pressed on the page at `on`; any form of the app gives the token
	private static Task<HttpResponseMessage> Press(Host host, string path, string on) =>
		host.Post(path, "/orders/1/edit", new Dictionary<string, string> { ["HX-Request"] = "true", ["Plumb-Stay"] = "true", ["HX-Current-URL"] = on });

	[Test]
	public async Task The_buttons_of_a_shown_item_act_in_place()
	{
		await using var plain = await Host.Start();
		await using var enhanced = await Host.Start(htmx: true);

		(await Page(plain, "/drafts/1")).Should().NotContain(" hx-").And.NotContain("plumb-notices");
		var page = await Page(enhanced, "/drafts/1");
		page.Should().Contain("action=\"/drafts/1/lock\" hx-post=\"/drafts/1/lock\" hx-target=\"#main\" hx-select=\"#main\"");
		page.Should().Contain("hx-headers=\"{&quot;Plumb-Stay&quot;:&quot;true&quot;,&quot;Plumb-From&quot;:&quot;/drafts/1&quot;}\"");
		// htmx keeps the focus through a swap only for an element that has an id
		page.Should().Contain("<button id=\"plumb-button-drafts-1-lock\"");
		page.Should().Contain("<div id=\"plumb-notices\" aria-live=\"polite\"></div><main id=\"main\">");
	}

	[Test]
	[Arguments("/drafts/1/lock", "http://localhost/drafts?page=2", "/drafts?page=2")]
	[Arguments("/drafts/1/lock", "http://elsewhere.example/drafts", "/drafts/1")]
	[Arguments("/drafts/1/lock", "http://localhost//elsewhere.example", "/drafts/1")]
	[Arguments("/drafts/1/lock", "javascript:alert(1)", "/drafts/1")]
	[Arguments("/drafts/1/delete", "http://localhost/drafts?page=2", "/drafts?page=2")]
	public async Task The_answer_goes_back_to_the_page_the_button_was_on_when_that_is_one_of_ours(string path, string on, string location)
	{
		await using var host = await Host.Start(htmx: true);

		using var response = await Press(host, path, on);

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		response.Headers.Location!.OriginalString.Should().Be(location);
		host.Drafts.Writes.Should().Be(1);
	}

	[Test]
	public async Task Deleting_what_the_page_is_about_leaves_the_page()
	{
		await using var host = await Host.Start(htmx: true);

		using var response = await Press(host, "/drafts/1/delete", "http://localhost/drafts/1");

		response.Headers.GetValues("HX-Redirect").Should().Equal("/drafts");
	}

	[Test]
	public async Task A_refusal_replaces_nothing_and_says_why_to_the_side()
	{
		await using var host = await Host.Start(htmx: true);
		host.Drafts.Stored = host.Drafts.Stored with { Locked = true };

		using var response = await Press(host, "/drafts/1/lock", "http://localhost/drafts/1");

		response.StatusCode.Should().Be(HttpStatusCode.Conflict);
		response.Headers.GetValues("HX-Reswap").Should().Equal("none");
		var body = await response.Content.ReadAsStringAsync();
		body.Should().StartWith(
			"<div id=\"plumb-notices\" aria-live=\"polite\" hx-swap-oob=\"true\"><div class=\"notices notices-error\" role=\"alert\" tabindex=\"-1\" autofocus><p>"
		);
		body.Should().NotContain("<main");
		host.Drafts.Writes.Should().Be(0);
	}

	[Test]
	public async Task The_page_it_comes_back_to_brings_the_messages_to_the_side()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/drafts/1", ("HX-Request", "true"), ("Plumb-Stay", "true"));

		page.Should().StartWith("<div id=\"plumb-notices\" aria-live=\"polite\" hx-swap-oob=\"true\"></div>").And.Contain("<main id=\"main\">");
	}

	// the address bar says the first page, and the row is on the second
	[Test]
	public async Task A_button_remembers_the_page_it_was_written_on()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/drafts/1?x=%22");

		page.Should().Contain("&quot;Plumb-From&quot;:&quot;/drafts/1?x=%22&quot;");
	}

	[Test]
	[Arguments("/drafts?cursor=7", "/drafts?cursor=7")]
	[Arguments("//elsewhere.example/drafts", "/drafts?page=2")]
	[Arguments("/\\elsewhere.example", "/drafts?page=2")]
	[Arguments("http://elsewhere.example/drafts", "/drafts?page=2")]
	public async Task The_answer_goes_back_to_that_page_when_it_is_a_path_of_ours(string from, string location)
	{
		await using var host = await Host.Start(htmx: true);

		using var response = await host.Post(
			"/drafts/1/lock",
			"/orders/1/edit",
			new Dictionary<string, string>
			{
				["HX-Request"] = "true",
				["Plumb-Stay"] = "true",
				["Plumb-From"] = from,
				["HX-Current-URL"] = "http://localhost/drafts?page=2"
			}
		);

		response.Headers.Location!.OriginalString.Should().Be(location);
	}
}
