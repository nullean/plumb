using System.Net;
using System.Text.Json.Serialization.Metadata;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>A module whose entity the JSON resolver cannot serialise stops the app at start, naming the type and the fix.</summary>
public class JsonContextTests
{
	private static async Task<WebApplication> Start(Action<IServiceCollection> add)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		// no resolver at all, as an app that left its context out
		builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = JsonTypeInfoResolver.Combine());
		add(builder.Services);
		var app = builder.Build();
		_ = app.MapModules();
		await app.StartAsync();
		return app;
	}

	[Test]
	public async Task A_resolver_without_the_entity_stops_the_app_and_names_it()
	{
		var start = () => Start(s => s.AddModules(m => m.Add<WidgetsModule>()).AddJson());

		var thrown = await start.Should().ThrowAsync<InvalidOperationException>();

		thrown.Which.Message.Should().Contain("WidgetsModule").And.Contain("typeof(Nullean.Plumb.Tests.Widget))").And.Contain("AddJson(YourJson.Default)");
	}

	[Test]
	public async Task A_context_given_to_AddJson_serialises_the_entity()
	{
		await using var app = await Start(s => s.AddModules(m => m.Add<WidgetsModule>()).AddJson(TestJson.Default));

		using var response = await app.GetTestClient().GetAsync("/widgets");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}
}
