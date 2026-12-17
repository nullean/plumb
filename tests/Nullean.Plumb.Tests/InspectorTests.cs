using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>A page of what the app mapped, for the developer running it and nobody else.</summary>
public sealed class InspectorTests
{
	private static async Task<(HttpStatusCode Status, string Body)> Get(string environment)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		await using var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules();
		_ = app.MapInspector();
		await app.StartAsync();
		using var response = await app.GetTestClient().GetAsync("/_plumb");
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task In_development_it_lists_each_module_its_routes_who_may_call_them_and_what_it_offers()
	{
		var (status, body) = await Get("Development");

		status.Should().Be(HttpStatusCode.OK);
		body.Should().Contain("<h2>WidgetsModule</h2>").And.Contain("<code>/widgets/{id}</code>").And.Contain("<code>application/json</code>");
		body.Should().Contain("signed in").And.Contain("open");
	}

	[Test]
	[Arguments("Production")]
	[Arguments("Staging")]
	public async Task Anywhere_else_there_is_nothing_there(string environment)
	{
		var (status, body) = await Get(environment);

		status.Should().Be(HttpStatusCode.NotFound);
		body.Should().NotContain("Widgets");
	}
}
