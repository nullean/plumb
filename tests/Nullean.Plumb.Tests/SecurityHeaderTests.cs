using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>The headers every production site sends: on by default once asked for, overridable, and never over what a response set itself.</summary>
public sealed class SecurityHeaderTests
{
	private static readonly string[] Managed =
	[
		"X-Content-Type-Options",
		"Referrer-Policy",
		"Content-Security-Policy",
		"Strict-Transport-Security",
		"Permissions-Policy"
	];

	private static async Task<WebApplication> Start(
		Action<SecurityHeadersOptions>? configure = null,
		string environment = "Production",
		bool add = true,
		string? header = null,
		string? value = null
	)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var plumb = builder.Services.AddModules().AddJson();
		if (!add)
			_ = plumb.WithoutSecurityHeaders();
		else if (configure is not null)
			_ = plumb.AddSecurityHeaders(configure);
		var app = builder.Build();
		_ = app.MapGet("/own", (HttpContext context) =>
		{
			if (header is not null)
				context.Response.Headers[header] = value;
			return Results.Text("ok");
		});
		app.MapModules();
		await app.StartAsync();
		return app;
	}

	private static async Task<HttpResponseMessage> Get(WebApplication app, string path, bool https)
	{
		using var client = app.GetTestClient();
		if (https)
			client.BaseAddress = new Uri("https://localhost");
		return await client.GetAsync(path);
	}

	private static string? One(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : null;

	[Test]
	public async Task The_defaults_are_sent_without_asking_on_every_answer_including_a_404_and_a_module_route()
	{
		await using var app = await Start();

		foreach (var path in new[] { "/own", "/nosuch", "/widgets/999" })
		{
			using var response = await Get(app, path, https: true);

			One(response, "X-Content-Type-Options").Should().Be("nosniff", path);
			One(response, "Referrer-Policy").Should().Be("strict-origin-when-cross-origin", path);
			One(response, "Content-Security-Policy").Should().Be("frame-ancestors 'self'", path);
			One(response, "Strict-Transport-Security").Should().Be("max-age=31536000", path);
		}
	}

	[Test]
	public async Task Nothing_is_sent_after_WithoutSecurityHeaders()
	{
		await using var app = await Start(add: false);

		using var response = await Get(app, "/own", https: true);

		Managed.Should().OnlyContain(name => One(response, name) == null);
	}

	[Test]
	public async Task Hsts_is_for_https_outside_development_only()
	{
		await using var production = await Start();
		await using var development = await Start(environment: "Development");

		using var plain = await Get(production, "/own", https: false);
		using var local = await Get(development, "/own", https: true);

		One(plain, "Strict-Transport-Security").Should().BeNull();
		One(plain, "X-Content-Type-Options").Should().Be("nosniff");
		One(local, "Strict-Transport-Security").Should().BeNull();
	}

	[Test]
	public async Task Each_header_can_be_changed_or_left_out_and_others_added()
	{
		await using var app = await Start(o =>
		{
			o.Nosniff = false;
			o.ReferrerPolicy = null;
			o.FrameAncestors = "https://embed.example";
			o.Hsts = TimeSpan.FromDays(1);
			o.HstsIncludeSubDomains = true;
			o.HstsPreload = true;
			_ = o.Header("Permissions-Policy", "camera=()");
		});

		using var response = await Get(app, "/own", https: true);

		One(response, "X-Content-Type-Options").Should().BeNull();
		One(response, "Referrer-Policy").Should().BeNull();
		One(response, "Content-Security-Policy").Should().Be("frame-ancestors https://embed.example");
		One(response, "Strict-Transport-Security").Should().Be("max-age=86400; includeSubDomains; preload");
		One(response, "Permissions-Policy").Should().Be("camera=()");
	}

	[Test]
	public async Task A_header_the_response_set_itself_is_kept()
	{
		await using var app = await Start(header: "Content-Security-Policy", value: "default-src 'none'");

		using var response = await Get(app, "/own", https: true);

		One(response, "Content-Security-Policy").Should().Be("default-src 'none'");
		One(response, "X-Content-Type-Options").Should().Be("nosniff");
	}

	[Test]
	public async Task Whatever_the_response_sets_wins_over_whatever_is_configured()
	{
		var token = Gen.String["abcdefghijklmnopqrstuvwxyz-=; '"].Where(s => s.Length > 0 && s.Trim() == s);
		var scenario = Gen.Select(Gen.Int[0, Managed.Length - 1].Select(i => Managed[i]), token, token, Gen.Bool, Gen.Bool);
		var failures = new List<string>();
		foreach (var (name, own, configured, https, development) in Enumerable.Range(0, 40).Select(_ => scenario.Single()))
		{
			await using var app = await Start(
				o =>
				{
					o.FrameAncestors = configured;
					o.ReferrerPolicy = configured;
					_ = o.Header("Permissions-Policy", configured);
				},
				development ? "Development" : "Production",
				header: name,
				value: own
			);
			using var response = await Get(app, "/own", https);
			if (One(response, name) != own)
				failures.Add($"{name}: {One(response, name)} over {own}");
			var hsts = One(response, "Strict-Transport-Security");
			if (name != "Strict-Transport-Security" && hsts is not null && (!https || development))
				failures.Add($"HSTS {hsts} on https={https} development={development}");
		}

		failures.Should().BeEmpty();
	}
}
