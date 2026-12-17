using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>Pages that load before the click, for a browser that can, and a cross-fade between pages.</summary>
public sealed class PrefetchTests
{
	private static async Task<Host> Start(bool prefetch)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var plumb = builder.Services.AddModules().AddJson().AddHtml();
		if (prefetch)
			_ = plumb.WithPrefetch();
		var app = builder.Build();
		app.MapModules();
		await app.StartAsync();
		return new Host(app);
	}

	[Test]
	public async Task A_page_names_a_rules_file_and_the_file_says_to_prefetch_on_hover()
	{
		await using var host = await Start(prefetch: true);

		using var page = await host.Send(HttpMethod.Get, "/widgets/1", "text/html");
		using var rules = await host.Client.GetAsync("/_plumb/prefetch.json");
		var json = await rules.Content.ReadAsStringAsync();

		page.Headers.GetValues("Speculation-Rules").Should().Equal("\"/_plumb/prefetch.json\"");
		rules.Content.Headers.ContentType!.MediaType.Should().Be("application/speculationrules+json");
		System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("prefetch")[0].GetProperty("eagerness").GetString().Should().Be("moderate");
		json.Should().Contain("nofollow").And.Contain("data-no-prefetch");
	}

	[Test]
	public async Task Only_a_page_names_the_file_and_without_the_call_nothing_does()
	{
		await using var on = await Start(prefetch: true);
		await using var off = await Start(prefetch: false);

		using var json = await on.Send(HttpMethod.Get, "/widgets/1");
		using var plain = await off.Send(HttpMethod.Get, "/widgets/1", "text/html");
		using var missing = await off.Client.GetAsync("/_plumb/prefetch.json");

		json.Headers.Contains("Speculation-Rules").Should().BeFalse();
		plain.Headers.Contains("Speculation-Rules").Should().BeFalse();
		((int)missing.StatusCode).Should().Be(404);
	}

	[Test]
	public async Task The_default_styles_cross_fade_pages_unless_motion_is_reduced()
	{
		await using var host = await Start(prefetch: false);
		using var page = await host.Send(HttpMethod.Get, "/widgets/1", "text/html");
		var sheet = System
			.Text
			.RegularExpressions
			.Regex
			.Match(await page.Content.ReadAsStringAsync(), "href=\"(/_plumb/styles\\.[0-9a-f]+\\.css)\"")
			.Groups[1]
			.Value;

		var css = await host.Client.GetStringAsync(sheet);

		css.Should().Contain("@media (prefers-reduced-motion: no-preference) { @view-transition { navigation: auto; } }");
	}
}
