using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AwesomeAssertions;
using Jot.Domain;
using Jot.Web;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>A note written by a signed-in user is theirs to change, and the last one read is remembered.</summary>
public class OwnerTests
{
	// stands in for GitHub; the code it is handed back says who is signing in
	private sealed class GitHub : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var body = request.RequestUri!.AbsolutePath.EndsWith("access_token", StringComparison.Ordinal)
				? $$"""{"access_token":"{{QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken))["code"]}}","token_type":"bearer"}"""
				: $$"""{"id":{{request.Headers.Authorization!.Parameter}},"login":"user{{request.Headers.Authorization.Parameter}}"}""";
			return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
		}
	}

	private static WebApplicationFactory<WebMarker> App() =>
		new WebApplicationFactory<WebMarker>().WithWebHostBuilder(host =>
		{
			_ = host.UseSetting("GitHub:ClientId", "id").UseSetting("GitHub:ClientSecret", "secret");
			_ = host.ConfigureTestServices(s => s.PostConfigure<OAuthOptions>("github", o => o.Backchannel = new HttpClient(new GitHub())));
		});

	private static HttpClient Client(WebApplicationFactory<WebMarker> app) =>
		app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });

	private static async Task<HttpClient> SignedIn(WebApplicationFactory<WebMarker> app, int user)
	{
		var client = Client(app);
		using var challenge = await client.GetAsync("/login");
		var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
		using var back = await client.GetAsync($"/signin-github?code={user}&state={Uri.EscapeDataString(state)}");
		return client;
	}

	private static async Task<HttpResponseMessage> Send(
		HttpClient client,
		HttpMethod method,
		string path,
		object? json = null,
		string accept = "application/json"
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
		if (json is not null)
			request.Content = JsonContent.Create(json);
		return await client.SendAsync(request);
	}

	private static async Task<Note> Create(HttpClient client, object note)
	{
		using var response = await Send(client, HttpMethod.Post, "/notes", note);
		return (await response.Content.ReadFromJsonAsync<Note>())!;
	}

	[Test]
	public async Task A_note_belongs_to_who_wrote_it_whatever_the_body_says()
	{
		await using var app = App();
		var alice = await SignedIn(app, 1);

		var note = await Create(alice, new { title = "Mine", owner = "2" });
		using var updated = await Send(alice, HttpMethod.Put, $"/notes/{note.Id}", new { title = "Still mine", owner = "2" });

		note.Owner.Should().Be("1");
		(await updated.Content.ReadFromJsonAsync<Note>())!.Owner.Should().Be("1");
	}

	[Test]
	public async Task Only_the_owner_may_change_it()
	{
		await using var app = App();
		var alice = await SignedIn(app, 1);
		var bob = await SignedIn(app, 2);
		var anonymous = Client(app);
		var note = await Create(alice, new { title = "Mine" });

		using var renamed = await Send(bob, HttpMethod.Post, $"/notes/{note.Id}/rename", new { title = "Bob's" });
		using var archived = await Send(bob, HttpMethod.Post, $"/notes/{note.Id}/archive");
		using var removed = await Send(bob, HttpMethod.Delete, $"/notes/{note.Id}");
		using var file = new MultipartFormDataContent { { new StringContent("milk"), "file", "list.txt" } };
		using var upload = new HttpRequestMessage(HttpMethod.Post, $"/notes/{note.Id}/import") { Content = file };
		upload.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
		using var imported = await bob.SendAsync(upload);
		using var nobody = await Send(anonymous, HttpMethod.Delete, $"/notes/{note.Id}");
		using var owner = await Send(alice, HttpMethod.Delete, $"/notes/{note.Id}");

		renamed.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		archived.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		removed.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		imported.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		nobody.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		owner.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task A_page_offers_the_buttons_to_the_owner_alone()
	{
		await using var app = App();
		var alice = await SignedIn(app, 1);
		var bob = await SignedIn(app, 2);
		var note = await Create(alice, new { title = "Mine" });

		using var theirs = await Send(alice, HttpMethod.Get, $"/notes/{note.Id}", accept: "text/html");
		using var others = await Send(bob, HttpMethod.Get, $"/notes/{note.Id}", accept: "text/html");

		(await theirs.Content.ReadAsStringAsync()).Should().Contain($"/notes/{note.Id}/edit").And.Contain($"/notes/{note.Id}/delete");
		(await others.Content.ReadAsStringAsync()).Should().NotContain($"/notes/{note.Id}/edit").And.NotContain($"/notes/{note.Id}/delete");
	}

	[Test]
	public async Task Removing_the_archived_leaves_other_peoples_alone()
	{
		await using var app = App();
		var alice = await SignedIn(app, 1);
		var bob = await SignedIn(app, 2);
		var note = await Create(alice, new { title = "Mine" });
		using var archived = await Send(alice, HttpMethod.Post, $"/notes/{note.Id}/archive");

		using var swept = await Send(bob, HttpMethod.Post, "/notes/remove-archived");
		using var still = await Send(bob, HttpMethod.Get, $"/notes/{note.Id}");

		still.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_note_written_without_signing_in_is_anyones()
	{
		await using var server = new Server<WebMarker>();
		var note = (await server.Notes())[0];

		using var response = await server.Send(HttpMethod.Delete, $"/notes/{note.Id}");

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task The_last_note_read_is_linked_until_it_is_gone()
	{
		await using var server = new Server<WebMarker>();
		var note = (await server.Notes())[0];
		_ = await server.Page($"/notes/{note.Id}");

		var list = await server.Page("/notes");
		using var removed = await server.Send(HttpMethod.Delete, $"/notes/{note.Id}");
		var after = await server.Page("/notes");

		list.Should().Contain("Last read: " + note.Title);
		after.Should().NotContain("Last read");
	}
}
