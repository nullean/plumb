using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb.Tests;

/// <summary>A new development database filled through the modules' own Create.</summary>
public sealed class SeedTests
{
	private static async Task<WebApplication> Start(string environment)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules();
		await app.StartAsync();
		return app;
	}

	[Test]
	public async Task In_development_each_seed_goes_through_the_modules_create_and_the_same_rows_come_every_time()
	{
		var counts = new List<string>();
		for (var run = 0; run < 2; run++)
		{
			await using var app = await Start("Development");

			var made = await app.SeedAsync();

			made.Should().BeGreaterThanOrEqualTo(3);
			var service = app.Services.GetRequiredService<WidgetService>();
			counts.Add(string.Join(",", service.All().Select(w => $"{w.Id}:{w.Name}:{w.Quantity}")));
			service.Calls.Should().Be(3);
		}

		counts[0].Should().Be(counts[1]).And.Contain("2:seed 0:1").And.Contain("4:seed 2:3");
	}

	[Test]
	[Arguments("Production")]
	[Arguments("Staging")]
	public async Task Anywhere_else_it_does_nothing(string environment)
	{
		await using var app = await Start(environment);

		var made = await app.SeedAsync();

		made.Should().Be(0);
		app.Services.GetRequiredService<WidgetService>().Calls.Should().Be(0);
	}

	[Test]
	public async Task A_seed_that_breaks_a_rule_stops_with_the_message_and_creates_nothing()
	{
		WidgetsModule.BreakSeed.Value = true;
		await using var app = await Start("Development");

		var act = () => app.SeedAsync();

		(await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("seed 0 of Widget").And.Contain("never negative");
		app.Services.GetRequiredService<WidgetService>().Calls.Should().Be(0);
	}
}
