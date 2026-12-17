using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Jot.Domain;
using Jot.Split.Api;
using Jot.Split.Modules.Notes;
using Jot.Split.Web;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>Two hosts over the same modules: what a module declares holds in both.</summary>
public class SplitTests
{
	[Test]
	public async Task The_api_answers_only_json()
	{
		await using var api = new Server<ApiMarker>();

		using var json = await api.Send(HttpMethod.Get, "/api/notes", "*/*");
		using var html = await api.Send(HttpMethod.Get, "/api/notes", "text/html");

		json.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
		html.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		(await api.Notes("/api")).Should().HaveCount(2);
	}

	[Test]
	public async Task The_api_host_serves_its_embedded_frontend()
	{
		await using var api = new Server<ApiMarker>("Production");

		using var page = await api.Send(HttpMethod.Get, "/new", "text/html");
		var html = await page.Content.ReadAsStringAsync();
		var script = html.Split("src=\"")[1].Split('"')[0];
		using var asset = await api.Send(HttpMethod.Get, script, "*/*");
		using var unknown = await api.Send(HttpMethod.Get, "/api/nothing", "text/html");

		html.Should().Contain("<main id=\"app\">");
		asset.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
		asset.Headers.CacheControl!.ToString().Should().Contain("immutable");
		unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task The_web_host_answers_only_html_with_default_pages_and_the_modules_actions()
	{
		await using var web = new Server<SplitWebMarker>();

		using var json = await web.Send(HttpMethod.Get, "/notes");
		var list = await web.Page("/notes");
		var first = list.Split("href=\"/notes/")[2].Split('"')[0];
		var show = await web.Page($"/notes/{first}");

		json.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		list.Should().Contain("<h1>Notes</h1>").And.Contain("Remove archived");
		show
			.Should()
			.Contain($"action=\"/notes/{first}/archive\"")
			.And
			.Contain($"action=\"/notes/{first}/delete\"")
			.And
			.Contain("popovertarget=\"plumb-delete\"");
	}

	[Test]
	public async Task A_rule_the_module_declares_holds_in_both()
	{
		await using var api = new Server<ApiMarker>();
		await using var web = new Server<SplitWebMarker>();

		using var client = await api.Send(HttpMethod.Post, "/api/notes", json: new { title = "" });
		using var browser = await web.Post("/notes", "/notes/new", ("Title", ""));

		client.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		browser.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
	}

	[Test]
	public async Task The_api_is_described_under_its_prefix_with_ids_and_bodies()
	{
		await using var api = new Server<ApiMarker>();

		var document = JsonDocument.Parse(await api.Client.GetStringAsync("/openapi/v1.json")).RootElement;
		var paths = document.GetProperty("paths");

		paths
			.EnumerateObject()
			.Select(p => p.Name)
			.Should()
			.BeEquivalentTo("/api/notes", "/api/notes/{id}", "/api/notes/{id}/archive", "/api/notes/{id}/rename", "/api/notes/remove-archived");
		var put = paths.GetProperty("/api/notes/{id}").GetProperty("put");
		put.GetProperty("parameters")[0].GetProperty("name").GetString().Should().Be("id");
		put
			.GetProperty("requestBody")
			.GetProperty("content")
			.GetProperty("application/json")
			.GetProperty("schema")
			.GetProperty("$ref")
			.GetString()
			.Should()
			.Be("#/components/schemas/Note");
	}

	[Test]
	public async Task Another_app_calls_the_api_with_the_generated_client()
	{
		await using var api = new Server<ApiMarker>();
		api.Client.BaseAddress = new Uri("http://localhost/api/");
		var notes = new NoteClient(api.Client, JsonSerializerOptions.Web);

		var created = await notes.CreateAsync(new Note { Title = "From another app" });
		await notes.RenameAsync(created.Id, new Rename { Title = "Renamed" });

		(await notes.ShowAsync(created.Id))!.Title.Should().Be("Renamed");
		(await notes.ListAsync()).Should().HaveCount(3);
	}
}
