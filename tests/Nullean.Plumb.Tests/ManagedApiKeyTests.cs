using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Auth;

namespace Nullean.Plumb.Tests;

/// <summary>The module an app writes over <see cref="ApiKeyManager"/>: a user's own keys, the secret once.</summary>
[Module("/keys")]
public sealed class KeysModule : Module<ApiKeyInfo, string, ApiKeyManager>
{
	protected override void Configure(ModuleBuilder<ApiKeyInfo, string, ApiKeyManager> f)
	{
		f.List.UseAsync((keys, request, cancellation) => keys.List(request.User.Identity!.Name!, cancellation));
		f.Create.UseAsync((keys, key, request, cancellation) => keys.Create(request.User.Identity!.Name!, key.Name, key.Scopes, key.Expires, cancellation));
		f.Delete.UseAsync((keys, id, request, cancellation) => keys.Revoke(request.User.Identity!.Name!, id, cancellation));
	}
}

[NotInParallel("managed-keys")]
public sealed class ManagedApiKeyTests
{
	private sealed class Clock : TimeProvider
	{
		public DateTimeOffset Now { get; set; } = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

		public override DateTimeOffset GetUtcNow() => Now;
	}

	private static async Task<(WebApplication App, Clock Clock, InMemoryApiKeyRecords Records)> Start()
	{
		var clock = new Clock();
		var records = new InMemoryApiKeyRecords();
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		builder.Services.AddSingleton<TimeProvider>(clock);
		builder.Services.AddSingleton<IApiKeyRecords>(records);
		_ = builder.Services.AddManagedApiKeys<InMemoryApiKeyRecords>();
		_ = builder.Services.AddModules().AddJson().AddAuth(auth => auth.ApiKey());
		builder.Services.AddAuthorization(o => o.AddPolicy("writers", p => p.RequireAuthenticatedUser().RequireScope("notes:write")));
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapGet("/whoami", (HttpContext c) => c.User.Identity!.Name).RequireAuthorization(
			p => p.AddAuthenticationSchemes(ApiKeyDefaults.Scheme).RequireAuthenticatedUser()
		);
		app.MapGet("/write", () => "written").RequireAuthorization(new AuthorizeAttribute("writers") { AuthenticationSchemes = ApiKeyDefaults.Scheme });
		// the people who make keys are signed in the way the test host signs them in, by header; the key is for the callers
		app.MapModules().RequireAuthorization(p => p.AddAuthenticationSchemes("header").RequireAuthenticatedUser());
		await app.StartAsync();
		return (app, clock, records);
	}

	private static async Task<(HttpResponseMessage Response, string Body)> Call(
		WebApplication app,
		HttpMethod method,
		string path,
		string? user = null,
		string? key = null,
		string? json = null
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (user is not null)
			request.Headers.Add("X-User", user);
		if (key is not null)
			request.Headers.Add("X-Api-Key", key);
		if (json is not null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		var response = await app.GetTestClient().SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	private static async Task<(string Id, string Secret)> Make(WebApplication app, string user, string json)
	{
		var (response, body) = await Call(app, HttpMethod.Post, "/keys", user, json: json);
		response.StatusCode.Should().Be(HttpStatusCode.Created);
		using var doc = JsonDocument.Parse(body);
		return (doc.RootElement.GetProperty("id").GetString()!, doc.RootElement.GetProperty("secret").GetString()!);
	}

	[Test]
	public async Task A_key_is_shown_once_stored_as_a_hash_and_signs_the_request_in_as_its_owner()
	{
		var (app, _, records) = await Start();
		await using var _ = app;

		var (id, secret) = await Make(app, "ada", "{\"name\":\"ci\",\"scopes\":[\"notes:write\"]}");
		var (listed, list) = await Call(app, HttpMethod.Get, "/keys", "ada");
		var (_, who) = await Call(app, HttpMethod.Get, "/whoami", key: secret);

		secret.Should().StartWith("plk_").And.HaveLength(4 + 43);
		list.Should().NotContain(secret).And.NotContain("secret").And.Contain("\"name\":\"ci\"");
		listed.StatusCode.Should().Be(HttpStatusCode.OK);
		who.Should().Be("ada");
		var stored = (await records.ListFor("ada", default)).Single();
		stored.Hash.Should().Be(ApiKeyManager.Hash(secret)).And.NotContain(secret);
		stored.Id.Should().Be(id);
	}

	[Test]
	public async Task The_scopes_it_was_given_are_what_the_policies_see()
	{
		var (app, _, _) = await Start();
		await using var _ = app;
		var (_, writer) = await Make(app, "ada", "{\"name\":\"w\",\"scopes\":[\"notes:write\"]}");
		var (_, reader) = await Make(app, "ada", "{\"name\":\"r\",\"scopes\":[\"notes:read\"]}");

		var (allowed, _) = await Call(app, HttpMethod.Get, "/write", key: writer);
		var (refused, _) = await Call(app, HttpMethod.Get, "/write", key: reader);

		allowed.StatusCode.Should().Be(HttpStatusCode.OK);
		refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task A_user_lists_and_revokes_only_their_own_keys()
	{
		var (app, _, _) = await Start();
		await using var _ = app;
		var (adaId, adaKey) = await Make(app, "ada", "{\"name\":\"a\",\"scopes\":[]}");
		var (graceId, graceKey) = await Make(app, "grace", "{\"name\":\"g\",\"scopes\":[]}");

		var (_, adas) = await Call(app, HttpMethod.Get, "/keys", "ada");
		var (theirs, _) = await Call(app, HttpMethod.Delete, $"/keys/{graceId}", "ada");
		var (own, _) = await Call(app, HttpMethod.Delete, $"/keys/{adaId}", "ada");
		var (after, _) = await Call(app, HttpMethod.Get, "/whoami", key: adaKey);
		var (graces, _) = await Call(app, HttpMethod.Get, "/whoami", key: graceKey);

		adas.Should().Contain(adaId).And.NotContain(graceId);
		theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
		own.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.OK);
		after.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		graces.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task An_expired_key_stops_working_and_last_used_is_stamped_at_most_once_a_minute()
	{
		var (app, clock, records) = await Start();
		await using var _ = app;
		var expires = clock.Now.AddDays(1).ToString("O");
		var (id, secret) = await Make(app, "ada", $"{{\"name\":\"t\",\"scopes\":[],\"expires\":\"{expires}\"}}");

		await Call(app, HttpMethod.Get, "/whoami", key: secret);
		var first = (await records.ListFor("ada", default)).Single().LastUsed;
		clock.Now = clock.Now.AddSeconds(30);
		await Call(app, HttpMethod.Get, "/whoami", key: secret);
		var soon = (await records.ListFor("ada", default)).Single().LastUsed;
		clock.Now = clock.Now.AddMinutes(2);
		await Call(app, HttpMethod.Get, "/whoami", key: secret);
		var later = (await records.ListFor("ada", default)).Single().LastUsed;
		clock.Now = clock.Now.AddDays(2);
		var (expired, _) = await Call(app, HttpMethod.Get, "/whoami", key: secret);

		first.Should().Be(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
		soon.Should().Be(first);
		later.Should().Be(first!.Value.AddSeconds(150));
		expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		id.Should().NotBeEmpty();
	}

	[Test]
	public async Task A_key_that_is_made_wrongly_is_refused_and_a_key_that_is_not_ours_is_not_one()
	{
		var (app, clock, _) = await Start();
		await using var _ = app;
		var manager = app.Services.GetRequiredService<ApiKeyManager>();

		var spaced = () => manager.Create("ada", "x", ["two words"], null).AsTask();
		var past = () => manager.Create("ada", "x", [], clock.Now.AddDays(-1)).AsTask();
		var (stranger, _) = await Call(app, HttpMethod.Get, "/whoami", key: "plk_nope");
		var (foreign, _) = await Call(app, HttpMethod.Get, "/whoami", key: "something-else");

		await spaced.Should().ThrowAsync<ArgumentException>();
		await past.Should().ThrowAsync<ArgumentException>();
		stranger.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		foreign.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}

	[Test]
	public async Task Every_secret_is_unique_and_hashes_to_a_different_value_and_only_its_own_hash_finds_it()
	{
		var (app, _, records) = await Start();
		await using var _ = app;
		var manager = app.Services.GetRequiredService<ApiKeyManager>();

		await Gen.Int[1, 8].SampleAsync(
			async count =>
			{
				var made = new List<ApiKeyInfo>();
				for (var i = 0; i < count; i++)
					made.Add(await manager.Create("owner" + count, "k" + i, [], null));

				made.Select(k => k.Secret).Distinct().Should().HaveCount(count);
				foreach (var key in made)
				{
					var found = await records.FindByHash(ApiKeyManager.Hash(key.Secret!), default);
					found!.Id.Should().Be(key.Id);
					(await records.FindByHash(ApiKeyManager.Hash(key.Secret + "x"), default)).Should().BeNull();
				}
			},
			iter: 20
		);
	}
}
