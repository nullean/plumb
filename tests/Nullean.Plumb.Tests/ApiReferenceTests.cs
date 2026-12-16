using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb.Tests;

/// <summary>The page over the OpenAPI document: off outside Development, and no script of its own.</summary>
public class ApiReferenceTests
{
	private static async Task<WebApplication> Start(string environment, Action<WebApplication> map)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		var app = builder.Build();
		map(app);
		await app.StartAsync();
		return app;
	}

	[Test]
	public async Task The_page_loads_the_pinned_script_over_the_document_in_development()
	{
		await using var app = await Start(Environments.Development, a => a.MapApiReference());

		var response = await app.GetTestClient().GetAsync("/scalar");
		var html = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		html.Should().Contain("data-url=\"/openapi/v1.json\"").And.Contain($"<script src=\"{ApiReference.DefaultScript}\"></script>");
		// nothing inline that a script-src without 'unsafe-inline' would block
		html.Should().NotContain("<script>");
	}

	[Test]
	public async Task The_script_the_document_and_the_path_are_the_apps_to_choose_and_the_path_base_is_kept()
	{
		await using var app = await Start(Environments.Production, a =>
		{
			a.UsePathBase("/api");
			a.UseRouting();
			_ = a.MapApiReference("/docs", "/spec.json", "/static/scalar.js?a=1&b=\"2\"", always: true);
		});

		var html = await app.GetTestClient().GetStringAsync("/api/docs");

		html.Should().Contain("data-url=\"/api/spec.json\"").And.Contain("src=\"/static/scalar.js?a=1&amp;b=&quot;2&quot;\"");
	}

	[Test]
	public async Task Nothing_is_served_in_production_unless_asked()
	{
		await using var app = await Start(Environments.Production, a => a.MapApiReference());

		var response = await app.GetTestClient().GetAsync("/scalar");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}
}
