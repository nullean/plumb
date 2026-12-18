using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>Tenants by the first segment of the path: <c>/acme/parchments</c>.</summary>
public sealed class TenantPathTests
{
	private static Task<PlumbHost> Start(Func<string, bool>? isTenant = null, string? pathBase = null) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddSingleton<IIdempotencyStore, MemoryIdempotency>();
			_ = builder.Services.AddModules().AddJson().AddHtml().WithTenants(TenantFrom.PathPrefix());
		}, app =>
		{
			if (pathBase is not null)
				_ = app.UsePathBase(pathBase);
			_ = app.UseTenantPath(isTenant);
			_ = app.UseRouting();
			app.MapModules();
		});

	private static async Task<(HttpResponseMessage Response, string Body)> Get(PlumbHost host, string path, string accept = "application/json")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_first_segment_is_the_tenant_and_the_rest_is_the_modules_own_route()
	{
		await using var host = await Start();

		var (_, acme) = await Get(host, "/acme/parchments");
		var (_, globex) = await Get(host, "/globex/parchments");
		var (own, _) = await Get(host, "/acme/parchments/1");
		var (other, _) = await Get(host, "/globex/parchments/1");

		acme.Should().Contain("Acme's").And.NotContain("Globex's");
		globex.Should().Contain("Globex's").And.NotContain("Acme's");
		own.StatusCode.Should().Be(HttpStatusCode.OK);
		other.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_request_with_no_tenant_in_the_path_is_nobodys_and_a_404()
	{
		await using var host = await Start();

		var (root, _) = await Get(host, "/");
		var (bare, _) = await Get(host, "/parchments");
		var (underscore, _) = await Get(host, "/_acme/parchments");

		root.StatusCode.Should().Be(HttpStatusCode.NotFound);
		bare.StatusCode.Should().Be(HttpStatusCode.NotFound);
		underscore.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task What_Plumb_writes_keeps_the_tenant_in_front_a_Location_a_link_and_a_form()
	{
		await using var host = await Start();

		using var request = new HttpRequestMessage(HttpMethod.Post, "/acme/parchments")
		{
			Content = new StringContent("{\"folio\":3}", Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var created = await host.Client.SendAsync(request);
		var (_, page) = await Get(host, "/acme/parchments", "text/html");
		var (_, form) = await Get(host, "/acme/parchments/new", "text/html");

		created.Headers.Location!.ToString().Should().StartWith("/acme/parchments/");
		page.Should().Contain("href=\"/acme/parchments/").And.NotContain("href=\"/parchments/");
		form.Should().Contain("action=\"/acme/parchments\"");
	}

	[Test]
	public async Task The_same_Idempotency_Key_of_two_tenants_is_two_requests()
	{
		await using var host = await Start();

		async Task<string?> Post(string tenant)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, $"/{tenant}/parchments")
			{
				Content = new StringContent("{\"folio\":9}", Encoding.UTF8, "application/json")
			};
			request.Headers.Accept.ParseAdd("application/json");
			request.Headers.Add("Idempotency-Key", "same-key");
			using var response = await host.Client.SendAsync(request);
			return response.Headers.Location?.ToString();
		}

		var a = await Post("acme");
		var g = await Post("globex");
		var a2 = await Post("acme");

		a.Should().StartWith("/acme/");
		g.Should().StartWith("/globex/");
		a2.Should().Be(a);
	}

	[Test]
	[Arguments("/acme/%2500")]
	[Arguments("/acme/parchments/%2500")]
	[Arguments("/%2500/parchments")]
	[Arguments("/ac%2500me/parchments")]
	public async Task A_NUL_in_the_path_is_a_404_and_not_a_failure_of_the_server(string path)
	{
		await using var host = await Start();

		var (response, _) = await Get(host, path);

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_segment_the_app_does_not_know_as_a_tenant_stays_in_the_path()
	{
		await using var host = await Start(t => t is "acme" or "globex");

		var (known, _) = await Get(host, "/acme/parchments");
		var (unknown, _) = await Get(host, "/initech/parchments");

		known.StatusCode.Should().Be(HttpStatusCode.OK);
		unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task It_sits_inside_the_apps_own_path_base()
	{
		await using var host = await Start(pathBase: "/site");

		var (response, _) = await Get(host, "/site/acme/parchments/1");
		using var request = new HttpRequestMessage(HttpMethod.Post, "/site/acme/parchments")
		{
			Content = new StringContent("{\"folio\":3}", Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var created = await host.Client.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		created.Headers.Location!.ToString().Should().StartWith("/site/acme/parchments/");
	}

	[Test]
	public async Task Whatever_the_first_segment_is_it_is_a_tenant_only_when_it_is_a_label_and_never_an_error()
	{
		await using var host = await Start();

		await Gen.String["abc-_.%/ XY09é"].SampleAsync(
			async segment =>
			{
				// a path that starts // is a host, which no client sends as a path
				var encoded = string.Join('/', segment.Split('/').Select(Uri.EscapeDataString));
				if (encoded.StartsWith('/') || encoded.Length == 0)
					return;
				var (response, body) = await Get(host, $"/{encoded}/parchments");

				((int)response.StatusCode).Should().BeLessThan(500);
				// only a label picks tenant rows, and only a tenant that owns rows shows any
				if (segment is not ("acme" or "globex"))
					body.Should().NotContain("Acme's").And.NotContain("Globex's");
			},
			iter: 120
		);
	}
}
