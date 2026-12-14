using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>Asking whether a write would be accepted, without making it.</summary>
public class ValidateRouteTests
{
	private static Task<Host> Start() => Host.Start(validate: true);

	private static Task<HttpResponseMessage> Ask(Host host, string path, string body) => host.Send(HttpMethod.Post, path, body: body);

	private static async Task<string> Text(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

	private static async Task<HttpResponseMessage> AsAda(Host host, string path, string body)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
		request.Headers.Add("X-User", "ada");
		return await host.Client.SendAsync(request);
	}

	[Test]
	[Arguments("/drafts/1/_validate", """{"title":"Second","revision":3}""")]
	[Arguments("/drafts/1/retitle/_validate", """{"title":"Second"}""")]
	public async Task What_would_be_accepted_is_answered_204_and_not_written(string path, string body)
	{
		await using var host = await Start();

		using var response = await Ask(host, path, body);

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Drafts.Writes.Should().Be(0);
	}

	[Test]
	[Arguments("/drafts/1/_validate", """{"title":"","revision":3}""", "A draft needs a title.")]
	[Arguments("/drafts/1/_validate", """{"title":"Second","revision":1}""", "A revision never goes back.")]
	[Arguments("/drafts/1/retitle/_validate", """{"title":""}""", "A draft needs a title.")]
	public async Task A_refusal_is_the_one_the_write_would_give(string path, string body, string message)
	{
		await using var host = await Start();

		using var response = await Ask(host, path, body);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Text(response)).Should().Contain(message);
		host.Drafts.Writes.Should().Be(0);
	}

	[Test]
	public async Task Asking_takes_the_same_permission_as_doing()
	{
		await using var host = await Start();

		using var stranger = await Ask(host, "/drafts/_validate", """{"title":"New"}""");
		using var signedIn = await AsAda(host, "/drafts/_validate", """{"title":"New"}""");

		stranger.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		signedIn.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Drafts.Writes.Should().Be(0);
	}

	[Test]
	public async Task What_cannot_be_done_to_an_item_cannot_be_asked_about()
	{
		await using var host = await Start();
		host.Drafts.Stored = host.Drafts.Stored with { Locked = true };

		using var response = await Ask(host, "/drafts/1/_validate", """{"title":"Second","revision":3}""");

		response.StatusCode.Should().Be(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task A_form_sent_without_a_token_is_refused()
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Post, "/drafts/1/_validate", body: "Title=Second", type: "application/x-www-form-urlencoded");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Text(response)).Should().Contain("That form was invalid or has expired.");
	}

	[Test]
	public async Task A_form_with_its_token_is_checked_and_not_saved()
	{
		await using var host = await Start();

		using var response = await host.Post("/drafts/1/_validate", "/drafts/1/edit", ("Title", "Second"), ("Revision", "3"));

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		host.Drafts.Writes.Should().Be(0);
	}

	[Test]
	public async Task There_are_no_validate_routes_unless_asked_for()
	{
		await using var host = await Host.Start();

		using var response = await Ask(host, "/drafts/1/retitle/_validate", """{"title":"Second"}""");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		host.Drafts.Writes.Should().Be(0);
	}
}
