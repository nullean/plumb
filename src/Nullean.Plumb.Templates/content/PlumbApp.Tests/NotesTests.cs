using System.Net;
using Nullean.Plumb.Testing;

namespace PlumbApp.Tests;

/// <summary>The notes slice through the whole app: its own <c>Program.cs</c>, in memory, nothing listening on a port.</summary>
public class NotesTests
{
	[Test]
	public async Task The_list_answers_JSON_to_a_client_that_asks_for_it()
	{
		await using var host = PlumbHost.ForApp<Program>();

		using var response = await host.SendAsync(HttpMethod.Get, "/notes");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await response.Content.ReadAsStringAsync()).Contains("Read the brief twice");
	}

	[Test]
	public async Task A_note_without_a_title_is_refused_with_a_400_that_names_the_field()
	{
		await using var host = PlumbHost.ForApp<Program>();

		using var response = await host.SendAsync(HttpMethod.Post, "/notes", json: """{"title":" "}""");
		var problem = await response.ReadProblemAsync(HttpStatusCode.BadRequest);

		_ = problem.ShouldHaveError("title", "A note needs a title.");
	}

	[Test]
	public async Task The_form_refuses_a_note_without_a_title_and_redirects_after_a_good_one()
	{
		await using var host = PlumbHost.ForApp<Program>();

		var refused = await host.PostFormAsync("/notes", "/notes/new", ("Title", " "));
		var accepted = await host.PostFormAsync("/notes", "/notes/new", ("Title", "Fine"));

		_ = refused.ShouldBeRejected("title", "A note needs a title.");
		_ = accepted.ShouldRedirect();
	}
}
