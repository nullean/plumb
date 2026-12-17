using System.Globalization;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>How long the app took, in the header a browser's network panel reads: in Development, and elsewhere when asked.</summary>
public sealed class ServerTimingTests
{
	private static async Task<string[]> Timing(string environment, bool ask, string path = "/widgets/1")
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var modules = builder.Services.AddModules().AddJson();
		if (ask)
			_ = modules.AddServerTiming();
		await using var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules();
		await app.StartAsync();
		using var response = await app.GetTestClient().GetAsync(path);
		return response.Headers.TryGetValues("Server-Timing", out var values) ? [.. values] : [];
	}

	[Test]
	public async Task Development_sends_it_on_every_answer_and_a_miss_too()
	{
		foreach (var path in new[] { "/widgets/1", "/widgets/99", "/nothing-here" })
		{
			var header = await Timing("Development", false, path);

			header.Should().ContainSingle().Which.Should().MatchRegex(@"^app;dur=\d+\.\d$");
		}
	}

	[Test]
	public async Task Elsewhere_it_is_left_out_unless_the_app_asks()
	{
		(await Timing("Production", false)).Should().BeEmpty();
		(await Timing("Production", true)).Should().ContainSingle();
	}

	[Test]
	public async Task A_timing_the_app_sets_stays_and_ours_comes_after_it()
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		await using var app = builder.Build();
		app.Use((context, next) =>
		{
			context.Response.Headers.Append("Server-Timing", "db;dur=5");
			return next(context);
		});
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules();
		await app.StartAsync();

		using var response = await app.GetTestClient().GetAsync("/widgets/1");

		var values = string.Join(",", response.Headers.GetValues("Server-Timing"));
		values.Should().StartWith("db;dur=5").And.MatchRegex(@",\s*app;dur=\d+\.\d$");
	}

	[Test]
	public void Whatever_the_time_it_is_written_with_a_dot_in_every_culture()
	{
		var culture = Gen.OneOf(Gen.Const("nl-NL"), Gen.Const("de-DE"), Gen.Const("fr-FR"), Gen.Const("en-US"));
		foreach (var name in Enumerable.Range(0, 10).Select(_ => culture.Single()))
		{
			var previous = CultureInfo.DefaultThreadCurrentCulture;
			CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(name);
			try
			{
				var text = Regex.Replace(Timing("Development", false).GetAwaiter().GetResult()[0], @"[0-9]+", "0");

				text.Should().Be("app;dur=0.0");
			}
			finally
			{
				CultureInfo.DefaultThreadCurrentCulture = previous;
			}
		}
	}
}
