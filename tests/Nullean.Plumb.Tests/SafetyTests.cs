using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class SafetyTests
{
	private static async Task<HttpResponseMessage> Api(
		Host host,
		HttpMethod method,
		string path,
		string? ifMatch = null,
		string? body = null,
		string? user = null
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (ifMatch is not null)
			request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
		if (user is not null)
			request.Headers.Add("X-User", user);
		if (body is not null)
			request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request);
	}

	private static async Task<string> Page(Host host, string path, string? user = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		if (user is not null)
			request.Headers.Add("X-User", user);
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	private const string Changed = """{"text":"Changed"}""";

	[Test]
	public async Task An_item_is_shown_with_its_version()
	{
		await using var host = await Host.Start();

		using var response = await Api(host, HttpMethod.Get, "/memos/1");

		response.Headers.ETag!.Tag.Should().Be("\"1\"");
	}

	private static async Task<HttpResponseMessage> Conditional(Host host, string? ifNoneMatch, string accept = "application/json", string path = "/memos/1")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		if (ifNoneMatch is not null)
			request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
		return await host.Client.SendAsync(request);
	}

	[Test]
	[Arguments("\"1\"")]
	[Arguments("W/\"1\"")]
	[Arguments("*")]
	[Arguments("\"7\", \"1\"")]
	[Arguments("\"7\",W/\"1\"")]
	public async Task A_client_that_has_the_current_version_is_told_so(string ifNoneMatch)
	{
		await using var host = await Host.Start();

		using var response = await Conditional(host, ifNoneMatch);

		response.StatusCode.Should().Be(HttpStatusCode.NotModified);
		response.Headers.ETag!.Tag.Should().Be("\"1\"");
		response.Headers.CacheControl!.ToString().Should().Be("max-age=60, private");
		response.Headers.Vary.Should().Contain("Accept");
		(await response.Content.ReadAsStringAsync()).Should().BeEmpty();
	}

	[Test]
	[Arguments(null)]
	[Arguments("\"7\"")]
	[Arguments("\"7\", \"8\"")]
	[Arguments("1")]
	public async Task A_client_that_has_another_version_gets_the_item(string? ifNoneMatch)
	{
		await using var host = await Host.Start();

		using var response = await Conditional(host, ifNoneMatch);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.ETag!.Tag.Should().Be("\"1\"");
		(await response.Content.ReadAsStringAsync()).Should().Contain("Draft");
	}

	[Test]
	public async Task A_page_answers_not_modified_too()
	{
		await using var host = await Host.Start();

		using var response = await Conditional(host, "\"1\"", "text/html");

		response.StatusCode.Should().Be(HttpStatusCode.NotModified);
		response.Headers.ETag!.Tag.Should().Be("\"1\"");
	}

	[Test]
	public async Task A_changed_item_is_sent_again()
	{
		await using var host = await Host.Start();
		using var changed = await Api(host, HttpMethod.Put, "/memos/1", "\"1\"", Changed);

		using var response = await Conditional(host, "\"1\"");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.ETag!.Tag.Should().Be("\"2\"");
	}

	[Test]
	public async Task An_item_that_is_not_there_is_a_404_with_no_cache_control()
	{
		await using var host = await Host.Start();

		using var response = await Conditional(host, "*", path: "/memos/2");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		response.Headers.CacheControl.Should().BeNull();
	}

	[Test]
	public async Task A_success_says_how_long_it_may_be_kept_and_a_refusal_says_nothing()
	{
		await using var host = await Host.Start(html: false);

		using var item = await Conditional(host, null);
		using var list = await host.Client.GetAsync("/pebbles");
		using var other = await host.Client.GetAsync("/pebbles?limit=99");

		item.Headers.CacheControl!.ToString().Should().Be("max-age=60, private");
		list.Headers.CacheControl!.ToString().Should().Be("max-age=5");
		other.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		other.Headers.CacheControl.Should().BeNull();
	}

	[Test]
	[Arguments(null, 428)]
	[Arguments("\"7\"", 412)]
	public async Task A_change_that_does_not_name_the_current_version_is_refused(string? ifMatch, int status)
	{
		await using var host = await Host.Start();

		using var put = await Api(host, HttpMethod.Put, "/memos/1", ifMatch, Changed);
		using var delete = await Api(host, HttpMethod.Delete, "/memos/1", ifMatch);

		((int)put.StatusCode, (int)delete.StatusCode).Should().Be((status, status));
		host.Memos.Stored!.Text.Should().Be("Draft");
	}

	[Test]
	public async Task A_change_that_does_is_made_and_answers_the_new_version()
	{
		await using var host = await Host.Start();

		using var response = await Api(host, HttpMethod.Put, "/memos/1", "\"1\"", Changed);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.ETag!.Tag.Should().Be("\"2\"");
		host.Memos.Stored!.Text.Should().Be("Changed");
	}

	[Test]
	public async Task A_write_that_slips_in_between_is_the_services_conflict_and_a_409()
	{
		await using var host = await Host.Start();
		host.Memos.Race = true;

		using var response = await Api(host, HttpMethod.Put, "/memos/1", "\"1\"", Changed);

		response.StatusCode.Should().Be(HttpStatusCode.Conflict);
		host.Memos.Stored!.Text.Should().Be("Draft");
	}

	[Test]
	public async Task A_form_carries_the_version_it_was_filled_from()
	{
		await using var host = await Host.Start();

		var form = await Page(host, "/memos/1/edit");
		using var stale = await host.Post("/memos/1", "/memos/1/edit", ("Text", "Late"), ("_version", "0"));
		using var current = await host.Post("/memos/1", "/memos/1/edit", ("Text", "On time"), ("_version", "1"));

		form.Should().Contain("name=\"_version\" value=\"1\"").And.NotContain("name=\"Version\"");
		stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
		current.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Memos.Stored!.Should().Be(new Memo { Id = 1, Text = "On time", Version = 2 });
	}

	[Test]
	public async Task Delete_asks_with_the_version_and_then_deletes()
	{
		await using var host = await Host.Start();

		var confirm = await Page(host, "/memos/1/delete");
		using var deleted = await host.Post("/memos/1/delete", "/memos/1/delete", ("_version", "1"));

		confirm.Should().Contain("name=\"_version\" value=\"1\"");
		deleted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Memos.Stored.Should().BeNull();
	}

	[Test]
	public async Task A_delete_can_say_why_not()
	{
		await using var host = await Host.Start();
		host.Memos.Stored = host.Memos.Stored! with { Pinned = true };

		using var response = await Api(host, HttpMethod.Delete, "/memos/1", "\"1\"");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).Should().Contain("A pinned memo stays.");
		host.Memos.Stored.Should().NotBeNull();
	}

	[Test]
	public async Task What_an_items_state_forbids_is_neither_offered_nor_done()
	{
		await using var host = await Host.Start();
		var open = await Page(host, "/memos/1");
		host.Memos.Stored = host.Memos.Stored! with { Locked = true };
		var locked = await Page(host, "/memos/1");

		using var put = await Api(host, HttpMethod.Put, "/memos/1", "\"1\"", Changed);
		using var publish = await Api(host, HttpMethod.Post, "/memos/1/publish", body: "{}");

		open.Should().Contain("/memos/1/edit").And.Contain("/memos/1/publish");
		locked.Should().NotContain("/memos/1/edit").And.NotContain("/memos/1/publish").And.Contain("/memos/1/delete");
		(put.StatusCode, publish.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Conflict));
		(host.Memos.Published, host.Memos.Stored!.Text).Should().Be((0, "Draft"));
	}

	[Test]
	public async Task A_button_is_offered_only_to_who_may_press_it()
	{
		await using var host = await Host.Start();

		var anonymous = await Page(host, "/memos/1");
		var signedIn = await Page(host, "/memos/1", "ada");
		using var refused = await Api(host, HttpMethod.Post, "/memos/1/purge", body: "{}");
		using var allowed = await Api(host, HttpMethod.Post, "/memos/1/purge", body: "{}", user: "ada");

		anonymous.Should().NotContain("/memos/1/purge").And.Contain("/memos/1/publish");
		signedIn.Should().Contain("/memos/1/purge");
		refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		allowed.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}
}
