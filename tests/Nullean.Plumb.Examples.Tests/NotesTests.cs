using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Jot.Domain;
using Jot.Web;
using Microsoft.AspNetCore.Http;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>The single app: one route, two representations.</summary>
public class NotesTests
{
	private static Server<WebMarker> Start() => new();

	[Test]
	[Arguments("text/html")]
	[Arguments("*/*")]
	[Arguments(null)]
	[Arguments("application/json;q=0.5, text/html")]
	public async Task A_browser_a_wildcard_and_a_missing_header_get_the_page(string? accept)
	{
		await using var server = Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/notes");
		if (accept is not null)
			_ = request.Headers.TryAddWithoutValidation("Accept", accept);

		using var response = await server.Client.SendAsync(request);

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		(await response.Content.ReadAsStringAsync()).Should().Contain("<h1>Notes</h1>").And.Contain("Sketch the routes");
	}

	[Test]
	public async Task An_unknown_address_is_the_apps_error_page_for_a_browser_and_problem_details_for_a_client()
	{
		await using var server = Start();

		using var browser = await server.Send(HttpMethod.Get, "/nosuch", "text/html");
		using var client = await server.Send(HttpMethod.Get, "/nosuch", "application/json");

		browser.StatusCode.Should().Be(HttpStatusCode.NotFound);
		(await browser.Content.ReadAsStringAsync()).Should().Contain("<h1>Page not found</h1>").And.Contain("Back to your notes");
		client.StatusCode.Should().Be(HttpStatusCode.NotFound);
		client.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
	}

	[Test]
	public async Task A_page_loads_the_built_frontend_out_of_the_assembly()
	{
		await using var server = new Server<WebMarker>("Production");

		var page = await server.Page("/notes/new");
		var script = page.Split("<script type=\"module\" src=\"")[1].Split('"')[0];
		var style = page.Split("<link rel=\"stylesheet\" href=\"")[1].Split('"')[0];
		using var js = await server.Send(HttpMethod.Get, script, "*/*");
		using var css = await server.Send(HttpMethod.Get, style, "text/css");

		page.Should().Contain("<char-count max=\"80\">").And.Contain("hx-boost=\"true\"");
		js.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
		css.Content.Headers.ContentType!.MediaType.Should().Be("text/css");
		js.Headers.CacheControl!.ToString().Should().Contain("immutable");
	}

	[Test]
	public async Task A_json_client_creates_a_note_and_gets_201_with_Location_and_the_note()
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Post, "/notes", json: new { title = "From a test", body = "Hello" });
		var note = (await response.Content.ReadFromJsonAsync<Note>())!;

		response.StatusCode.Should().Be(HttpStatusCode.Created);
		response.Headers.Location!.OriginalString.Should().Be($"/notes/{note.Id}");
		note.Should().BeEquivalentTo(new { Title = "From a test", Body = "Hello" });
	}

	[Test]
	public async Task A_rejected_body_reports_every_broken_rule_and_stores_nothing()
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Post, "/notes", json: new { title = " ", body = new string('x', 2001) });
		var problem = await response.ReadProblemAsync(HttpStatusCode.BadRequest);

		_ = problem.ShouldHaveError("title", "A note needs a title.").ShouldHaveError("body", "A body is at most 2000 characters.");
		problem.Errors.Keys.Should().BeEquivalentTo("title", "body");
		(await server.Notes()).Should().HaveCount(2);
	}

	[Test]
	public async Task A_rule_about_the_whole_note_is_keyed_by_its_name()
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Post, "/notes", json: new { title = "Same words", body = "same words" });

		(await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("body-repeats-title");
	}

	[Test]
	public async Task A_rejected_form_comes_back_as_a_422_page_with_what_was_typed()
	{
		await using var server = Start();

		var response = await server.Host.PostFormAsync("/notes", "/notes/new", ("Title", "   "), ("Body", "Keep what I typed"));

		_ = response.ShouldBeRejected("title", "A note needs a title.");
		response.Html.Should().Contain("Keep what I typed").And.Contain("""aria-invalid="true" aria-describedby="title-error""");
	}

	[Test]
	public async Task A_form_post_redirects_to_the_new_note_and_a_textarea_is_stored_with_line_feeds()
	{
		await using var server = Start();

		using var response = await server.Post("/notes", "/notes/new", ("Title", "From a form"), ("Body", "one\r\ntwo"));
		var added = (await server.Notes())[2];

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		response.Headers.Location!.OriginalString.Should().Be($"/notes/{added.Id}");
		added.Body.Should().Be("one\ntwo");
	}

	[Test]
	public async Task A_form_post_without_the_token_is_refused_and_changes_nothing()
	{
		await using var server = Start();
		var seeded = (await server.Notes())[0].Id;

		using var create = await server.Client.PostAsync("/notes", new FormUrlEncodedContent([new("Title", "no token")]));
		using var edit = await server.Client.PostAsync($"/notes/{seeded}", new FormUrlEncodedContent([new("Title", "no token")]));
		using var delete = await server.Client.PostAsync($"/notes/{seeded}/delete", new FormUrlEncodedContent([]));
		// a browser names where a POST came from, even one with no body and no content type
		using var bare = new HttpRequestMessage(HttpMethod.Post, $"/notes/{seeded}/archive") { Headers = { { "Origin", "https://evil.example" } } };
		using var action = await server.Client.SendAsync(bare);

		new[] { create, edit, delete, action }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.BadRequest);
		var notes = await server.Notes();
		notes.Should().HaveCount(2);
		notes[0].Should().BeEquivalentTo(new { Title = "Read the brief twice", Archived = false });
	}

	[Test]
	public async Task A_note_that_does_not_exist_is_a_404_in_either_representation()
	{
		await using var server = Start();
		const string missing = "/notes/00000999-0000-0000-0000-000000000000";

		using var json = await server.Send(HttpMethod.Get, missing);
		using var html = await server.Send(HttpMethod.Get, missing, "text/html");

		json.StatusCode.Should().Be(HttpStatusCode.NotFound);
		json.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		html.StatusCode.Should().Be(HttpStatusCode.NotFound);
		(await html.Content.ReadAsStringAsync()).Should().Contain("Note not found.");
	}

	[Test]
	public async Task A_browser_edits_with_a_form_post_and_a_rejected_edit_shows_the_edit_form_again()
	{
		await using var server = Start();
		var id = (await server.Notes())[0].Id;

		using var rejected = await server.Post($"/notes/{id}", $"/notes/{id}/edit", ("Title", ""));
		using var accepted = await server.Post($"/notes/{id}", $"/notes/{id}/edit", ("Title", "Edited in a form"));

		rejected.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		(await rejected.Content.ReadAsStringAsync()).Should().Contain($"action=\"/notes/{id}\"").And.Contain("A note needs a title.");
		accepted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		(await server.Notes())[0].Title.Should().Be("Edited in a form");
	}

	[Test]
	public async Task The_rule_about_change_holds_on_an_update()
	{
		await using var server = Start();
		var id = (await server.Notes())[0].Id;
		using var archived = await server.Send(HttpMethod.Post, $"/notes/{id}/archive", json: new { });

		using var response = await server.Send(HttpMethod.Put, $"/notes/{id}", json: new { title = "Back again", archived = false });

		archived.StatusCode.Should().Be(HttpStatusCode.OK);
		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Values.Single().Should().Equal("An archived note stays archived.");
		(await server.Notes())[0].Archived.Should().BeTrue();
	}

	[Test]
	public async Task Deleting_answers_204_to_a_client_and_303_to_a_browser_and_then_the_note_is_gone()
	{
		await using var server = Start();
		var notes = await server.Notes();

		using var byClient = await server.Send(HttpMethod.Delete, $"/notes/{notes[0].Id}");
		using var again = await server.Send(HttpMethod.Delete, $"/notes/{notes[0].Id}");
		using var byForm = await server.Post($"/notes/{notes[1].Id}/delete", $"/notes/{notes[1].Id}");

		byClient.StatusCode.Should().Be(HttpStatusCode.NoContent);
		again.StatusCode.Should().Be(HttpStatusCode.NotFound);
		byForm.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		byForm.Headers.Location!.OriginalString.Should().Be("/notes");
		(await server.Page("/notes")).Should().Contain("Nothing here yet.");
	}

	[Test]
	public async Task The_replaced_page_the_actions_and_the_slices_own_routes_are_there()
	{
		await using var server = Start();
		var note = (await server.Notes())[0];
		var id = note.Id;

		var before = await server.Page($"/notes/{id}");
		using var archive = await server.Post($"/notes/{id}/archive", $"/notes/{id}");
		var after = await server.Page($"/notes/{id}");
		using var clear = await server.Post("/notes/remove-archived", "/notes");

		before.Should().Contain($"action=\"/notes/{id}/archive\"").And.Contain($"<title>{note.Title}</title>");
		archive.Headers.Location!.OriginalString.Should().Be($"/notes/{id}");
		after.Should().Contain("""<p class="badge">Archived</p>""").And.NotContain($"action=\"/notes/{id}/archive\"");
		clear.Headers.Location!.OriginalString.Should().Be("/notes");
		(await server.Notes()).Should().HaveCount(1);
		(await server.Client.GetStringAsync("/notes/export")).Should().Be("Sketch the routes");
		(await server.Client.GetAsync("/")).Headers.Location!.OriginalString.Should().Be("/notes");
	}

	// NoteShowComposer, the generic AppComposer<FormModel<Note>> and ShellComposer: each page is given the model its composer built
	[Test]
	public async Task Every_page_sits_in_the_chrome_with_the_model_composed_for_it()
	{
		await using var server = Start();
		var note = (await server.Notes())[0];

		var show = await server.Page($"/notes/{note.Id}");
		var form = await server.Page("/notes/new");
		var list = await server.Page("/notes");
		using var response = await server.Client.GetAsync($"/notes/{Guid.Empty}");
		var missing = await response.Content.ReadAsStringAsync();

		foreach (var page in new[] { show, form, list, missing })
			page.Should().Contain("""<a href="/notes" aria-current="page">Notes</a>""");
		show.Should().Contain($"<title>{note.Title}</title>").And.Contain("<footer>2 notes</footer>");
		form.Should().Contain("<title>Notes</title>").And.Contain("<footer>2 notes</footer>");
		// the default list page and the error page are in Common/Layout, not the notes' own section
		list.Should().NotContain("<footer>");
		missing.Should().NotContain("<footer>");
	}

	[Test]
	public async Task An_action_with_input_is_validated()
	{
		await using var server = Start();
		var id = (await server.Notes())[0].Id;

		using var rejected = await server.Send(HttpMethod.Post, $"/notes/{id}/rename", json: new { title = "" });
		using var renamed = await server.Send(HttpMethod.Post, $"/notes/{id}/rename", json: new { title = "Renamed" });

		rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		renamed.StatusCode.Should().Be(HttpStatusCode.OK);
		(await server.Notes())[0].Title.Should().Be("Renamed");
	}
}
