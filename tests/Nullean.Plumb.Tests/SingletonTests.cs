using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>A resource there is one of: <c>/prefs</c>, shown, replaced and acted on with no id in the address.</summary>
public sealed class SingletonTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Call(
		Host host,
		HttpMethod method,
		string path,
		string? json = null,
		string? match = null,
		string accept = "application/json"
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd(accept);
		if (match is not null)
			request.Headers.TryAddWithoutValidation("If-Match", match);
		if (json is not null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_module_route_is_the_item_and_it_has_an_etag()
	{
		await using var host = await Host.Start();

		var (response, body) = await Call(host, HttpMethod.Get, "/prefs");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.ETag!.Tag.Should().Be("\"1\"");
		body.Should().Contain("\"theme\":\"light\"").And.Contain("\"pageSize\":20");
	}

	[Test]
	public async Task A_replace_needs_the_version_checks_the_rules_and_changes_it()
	{
		await using var host = await Host.Start();

		var (without, _) = await Call(host, HttpMethod.Put, "/prefs", "{\"theme\":\"dark\",\"pageSize\":50}");
		var (stale, _) = await Call(host, HttpMethod.Put, "/prefs", "{\"theme\":\"dark\"}", "\"9\"");
		var (invalid, problem) = await Call(host, HttpMethod.Put, "/prefs", "{\"theme\":\"\"}", "\"1\"");
		var (changed, body) = await Call(host, HttpMethod.Put, "/prefs", "{\"theme\":\"dark\",\"pageSize\":50}", "\"1\"");

		without.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
		stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
		invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		problem.Should().Contain("Pick a theme.");
		changed.StatusCode.Should().Be(HttpStatusCode.OK);
		body.Should().Contain("\"theme\":\"dark\"").And.Contain("\"version\":2");
		host.Prefs.Current.PageSize.Should().Be(50);
	}

	[Test]
	public async Task An_action_is_a_segment_after_the_module_route()
	{
		await using var host = await Host.Start();
		await Call(host, HttpMethod.Put, "/prefs", "{\"theme\":\"dark\",\"pageSize\":50}", "\"1\"");

		var (response, _) = await Call(host, HttpMethod.Post, "/prefs/reset");

		((int)response.StatusCode).Should().BeInRange(200, 299);
		host.Prefs.Current.PageSize.Should().Be(20);
		host.Prefs.Current.Theme.Should().Be("dark");
	}

	[Test]
	public async Task There_is_no_list_no_create_and_no_item_under_it()
	{
		await using var host = await Host.Start();

		var (create, _) = await Call(host, HttpMethod.Post, "/prefs", "{}");
		var (delete, _) = await Call(host, HttpMethod.Delete, "/prefs");
		var (item, _) = await Call(host, HttpMethod.Get, "/prefs/1");

		// a POST to the address is the form of the replace, never a create
		create.StatusCode.Should().NotBe(HttpStatusCode.Created);
		host.Prefs.Current.Version.Should().Be(1);
		delete.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
		item.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task The_page_shows_it_and_the_edit_form_posts_back_to_the_same_address()
	{
		await using var host = await Host.Start();

		var (show, page) = await Call(host, HttpMethod.Get, "/prefs", accept: "text/html");
		var (edit, form) = await Call(host, HttpMethod.Get, "/prefs/edit", accept: "text/html");

		show.StatusCode.Should().Be(HttpStatusCode.OK);
		page.Should().Contain("light").And.Contain("href=\"/prefs/edit\"").And.Contain("action=\"/prefs/reset\"");
		edit.StatusCode.Should().Be(HttpStatusCode.OK);
		form.Should().Contain("action=\"/prefs\"").And.Contain("name=\"Theme\"");
	}

	[Test]
	public async Task The_typed_routes_have_no_id()
	{
		await Task.CompletedTask;

		PrefsRoutes.Show().Should().Be("/prefs");
		PrefsRoutes.Edit().Should().Be("/prefs/edit");
		PrefsRoutes.Reset().Should().Be("/prefs/reset");
	}

	[Test]
	public async Task Whatever_is_saved_it_reads_back_and_the_version_counts_the_saves()
	{
		await using var host = await Host.Start();
		var theme = Gen.Char["abc"].List[1, 8].Select(c => string.Concat(c));
		var saves = 0;
		foreach (var (name, size) in Enumerable.Range(0, 20).Select(_ => Gen.Select(theme, Gen.Int[1, 100]).Single()))
		{
			var (response, _) = await Call(host, HttpMethod.Put, "/prefs", $"{{\"theme\":\"{name}\",\"pageSize\":{size}}}", $"\"{saves + 1}\"");
			response.StatusCode.Should().Be(HttpStatusCode.OK);
			saves++;

			var (_, body) = await Call(host, HttpMethod.Get, "/prefs");
			body.Should().Contain($"\"theme\":\"{name}\"").And.Contain($"\"pageSize\":{size}").And.Contain($"\"version\":{saves + 1}");
		}
	}
}
