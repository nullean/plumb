using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>An app that is several tenants': whose a request is, and what that changes for Plumb.</summary>
public sealed class TenancyTests
{
	private static Task<PlumbHost> Start(Func<HttpContext, string?> resolve) =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddSingleton<IIdempotencyStore, MemoryIdempotency>();
				_ = builder.Services.AddModules().AddJson().WithTenants(resolve);
			},
			app => app.MapModules()
		);

	private static async Task<HttpResponseMessage> Get(PlumbHost host, string path, string? tenant, string? host2 = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (tenant is not null)
			request.Headers.Add("X-Tenant", tenant);
		if (host2 is not null)
			request.Headers.Host = host2;
		return await host.Client.SendAsync(request);
	}

	[Test]
	public async Task A_call_gets_the_tenant_and_a_service_that_filters_by_it_shows_only_its_own()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));

		var acme = await (await Get(host, "/parchments", "acme")).Content.ReadAsStringAsync();
		var globex = await (await Get(host, "/parchments", "globex")).Content.ReadAsStringAsync();

		acme.Should().Contain("Acme's").And.NotContain("Globex's");
		globex.Should().Contain("Globex's").And.NotContain("Acme's");
	}

	[Test]
	public async Task What_is_another_tenants_is_a_404_not_a_403()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));

		using var own = await Get(host, "/parchments/1", "acme");
		using var other = await Get(host, "/parchments/1", "globex");

		own.StatusCode.Should().Be(HttpStatusCode.OK);
		other.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_request_that_is_nobodys_is_a_404_and_calls_nothing()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));

		using var none = await Get(host, "/parchments", null);
		using var blank = await Get(host, "/parchments/1", "");

		none.StatusCode.Should().Be(HttpStatusCode.NotFound);
		blank.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task An_app_with_no_tenants_has_none_and_is_as_it_was()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/parchments");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().Be("[]");
	}

	[Test]
	public async Task The_same_idempotency_key_of_two_tenants_is_two_requests()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));

		async Task<HttpResponseMessage> Post(string tenant)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, "/parchments")
			{
				Content = new StringContent("{\"text\":\"x\"}", System.Text.Encoding.UTF8, "application/json")
			};
			request.Headers.Accept.ParseAdd("application/json");
			request.Headers.Add("X-Tenant", tenant);
			request.Headers.Add("Idempotency-Key", "same-key");
			return await host.Client.SendAsync(request);
		}

		using var first = await Post("acme");
		using var other = await Post("globex");
		using var retry = await Post("acme");

		first.StatusCode.Should().Be(HttpStatusCode.Created);
		other.StatusCode.Should().Be(HttpStatusCode.Created);
		other.Headers.Contains("Idempotency-Replayed").Should().BeFalse();
		retry.Headers.GetValues("Idempotency-Replayed").Should().Equal("true");
		host.Service<ParchmentStore>().Created.Should().Be(2);
	}

	[Test]
	public async Task A_subdomain_is_the_tenant_and_nothing_else_is()
	{
		await using var host = await Start(TenantFrom.Subdomain("example.com"));

		using var acme = await Get(host, "/parchments/1", null, "acme.example.com");
		using var root = await Get(host, "/parchments/1", null, "example.com");
		using var deep = await Get(host, "/parchments/1", null, "a.b.example.com");
		using var alien = await Get(host, "/parchments/1", null, "acme.example.org");

		acme.StatusCode.Should().Be(HttpStatusCode.OK);
		root.StatusCode.Should().Be(HttpStatusCode.NotFound);
		deep.StatusCode.Should().Be(HttpStatusCode.NotFound);
		alien.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_claim_is_the_tenant_of_whoever_signed_in()
	{
		var claim = TenantFrom.Claim("tid");
		var signedIn = new DefaultHttpContext
		{
			User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("tid", "acme")], "test"))
		};

		claim(signedIn).Should().Be("acme");
		claim(new DefaultHttpContext()).Should().BeNull();
		await Task.CompletedTask;
	}

	[Test]
	public void Whatever_the_host_a_subdomain_of_the_base_is_one_label_and_no_other_host_has_a_tenant()
	{
		var label = Gen.Char["abcXYZ019-"].List[1, 10].Select(c => string.Concat(c));
		var resolve = TenantFrom.Subdomain("example.com");

		label.Sample(l =>
		{
			var own = new DefaultHttpContext();
			own.Request.Host = new HostString($"{l}.example.com");
			var nested = new DefaultHttpContext();
			nested.Request.Host = new HostString($"{l}.{l}.example.com");
			var other = new DefaultHttpContext();
			other.Request.Host = new HostString($"{l}.example.net");

			resolve(own).Should().Be(l.ToLowerInvariant());
			resolve(nested).Should().BeNull();
			resolve(other).Should().BeNull();
		});
	}

	private static async Task<HttpResponseMessage> Post(PlumbHost host, string tenant, string text)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/parchments")
		{
			Content = new StringContent($"{{\"text\":\"{text}\"}}", System.Text.Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		request.Headers.Add("X-Tenant", tenant);
		return await host.Client.SendAsync(request);
	}

	[Test]
	public async Task A_change_says_whose_it_was_and_a_tenants_feed_has_only_its_own()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var feed = host.Service<ChangeFeeds>().For<Parchment>();
		await using var all = feed.Watch(stop.Token).GetAsyncEnumerator(stop.Token);
		await using var globex = feed.Watch("globex", stop.Token).GetAsyncEnumerator(stop.Token);

		using var a = await Post(host, "acme", "first");
		using var g = await Post(host, "globex", "second");

		(await all.MoveNextAsync()).Should().BeTrue();
		all.Current.Tenant.Should().Be("acme");
		(await all.MoveNextAsync()).Should().BeTrue();
		all.Current.Tenant.Should().Be("globex");
		(await globex.MoveNextAsync()).Should().BeTrue();
		globex.Current.Item!.Text.Should().Be("second");
	}

	[Test]
	public async Task The_events_stream_of_a_tenant_carries_its_own_changes_and_nobody_elses()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using var request = new HttpRequestMessage(HttpMethod.Get, "/parchments/events");
		request.Headers.Accept.ParseAdd("text/event-stream");
		request.Headers.Add("X-Tenant", "acme");
		using var stream = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
		using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(stop.Token));

		using var other = await Post(host, "globex", "not-for-acme");
		using var own = await Post(host, "acme", "for-acme");
		string? data = null;
		while (await reader.ReadLineAsync(stop.Token) is { } line)
		{
			if (!line.StartsWith("data:", StringComparison.Ordinal))
				continue;
			data = line;
			break;
		}

		data.Should().Contain("for-acme").And.NotContain("not-for-acme");
	}
}
