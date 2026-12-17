using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using Views = Fixtures.Views;

namespace Nullean.Plumb.Tests;

/// <summary>What a browser is answered when there is nothing to show: a page, in the app's layout, and no more than it should say.</summary>
public sealed class ErrorPageTests
{
	private const string Secret = "the connection string is hunter2";

	private static async Task<Host> Start(string environment = "Production", bool layout = false, bool statusPages = true)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var plumb = builder.Services.AddModules().AddJson().AddHtml();
		if (!statusPages)
			_ = plumb.WithoutStatusCodePages();
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		_ = app.MapGet("/boom", (Func<string>)(() => throw new InvalidOperationException(Secret)));
		_ = app.MapGet("/forbidden", () => Results.Forbid());
		_ = app.MapGet("/gone", () => Results.NotFound());
		_ = app.MapGet("/teapot", () => Results.StatusCode(418));
		_ = app.MapGet("/says", () => Results.Text("Nothing of yours is here.", "text/plain", null, StatusCodes.Status404NotFound));
		_ = app.MapGet("/problem", () => Results.Problem("No such thing.", statusCode: StatusCodes.Status404NotFound));
		app.MapModules();
		await app.StartAsync();
		var host = new Host(app);
		if (layout)
			host.Views.Layout = (page, _) => new(Views.Shell.Create(page));
		return host;
	}

	[Test]
	[Arguments("/nosuch", 404, "Page not found")]
	[Arguments("/gone", 404, "Page not found")]
	[Arguments("/forbidden", 403, "Not allowed")]
	[Arguments("/boom", 500, "Something went wrong")]
	public async Task A_browser_gets_a_page_where_there_was_nothing(string path, int status, string title)
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, path, "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
		var html = await response.Content.ReadAsStringAsync();

		((int)response.StatusCode).Should().Be(status);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		html.Should().StartWith("<!DOCTYPE html>").And.Contain($"<title>{title}</title>").And.Contain($"<h1>{title}</h1>").And.Contain("href=\"/\">Home</a>");
		html.Should().Contain("/_plumb/styles.");
	}

	[Test]
	[Arguments("application/json")]
	[Arguments("*/*")]
	[Arguments(null)]
	public async Task A_client_that_accepts_problem_details_gets_them_where_there_was_nothing(string? accept)
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, "/nosuch", accept);
		using var patched = await host.Send(HttpMethod.Patch, "/widgets/1", accept);
		using var forbidden = await host.Send(HttpMethod.Get, "/forbidden", accept);

		((int)response.StatusCode).Should().Be(404);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await response.Content.ReadAsStringAsync()).Should().Contain("\"status\":404");
		((int)patched.StatusCode).Should().Be(405);
		patched.Content.Headers.Allow.Should().NotBeEmpty();
		patched.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		((int)forbidden.StatusCode).Should().Be(403);
		forbidden.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
	}

	[Test]
	public async Task A_client_that_refuses_problem_details_is_answered_as_before()
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, "/nosuch", "text/html;q=0");

		(await response.Content.ReadAsStringAsync()).Should().BeEmpty();
		((int)response.StatusCode).Should().Be(404);
	}

	[Test]
	public async Task WithoutStatusCodePages_leaves_the_answer_empty()
	{
		await using var host = await Start(statusPages: false);

		using var response = await host.Send(HttpMethod.Get, "/nosuch", "application/json");
		using var patched = await host.Send(HttpMethod.Patch, "/widgets/1", "application/json");

		(await response.Content.ReadAsStringAsync()).Should().BeEmpty();
		(await patched.Content.ReadAsStringAsync()).Should().BeEmpty();
		((int)patched.StatusCode).Should().Be(405);
	}

	[Test]
	public async Task A_module_route_keeps_its_problem_details_for_a_json_client_and_its_own_page_for_a_browser()
	{
		await using var host = await Start();

		using var json = await host.Send(HttpMethod.Get, "/widgets/999");
		using var html = await host.Send(HttpMethod.Get, "/widgets/999", "text/html");

		json.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await html.Content.ReadAsStringAsync()).Should().NotContain("There is nothing at this address.");
	}

	[Test]
	[Arguments("/says", "Nothing of yours is here.")]
	[Arguments("/problem", "No such thing.")]
	public async Task An_answer_with_a_body_is_left_alone(string path, string text)
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, path, "text/html");

		(await response.Content.ReadAsStringAsync()).Should().Contain(text).And.NotContain("Home</a>");
	}

	[Test]
	public async Task Only_a_403_a_404_and_a_500_get_a_page()
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, "/teapot", "text/html");

		((int)response.StatusCode).Should().Be(418);
		(await response.Content.ReadAsStringAsync()).Should().BeEmpty();
	}

	[Test]
	public async Task An_exception_is_not_described_to_a_browser_outside_development()
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, "/boom", "text/html");

		(await response.Content.ReadAsStringAsync()).Should().NotContain("hunter2").And.NotContain("InvalidOperationException").And.NotContain("at Nullean");
	}

	[Test]
	public async Task An_exception_is_left_to_the_developer_exception_page_in_development()
	{
		await using var host = await Start("Development");

		using var response = await host.Send(HttpMethod.Get, "/boom", "text/html");
		var html = await response.Content.ReadAsStringAsync();

		html.Should().Contain("hunter2").And.NotContain("Something went wrong");
	}

	[Test]
	public async Task An_exception_stays_an_exception_to_a_client_that_wants_json()
	{
		await using var host = await Start();

		await FluentActions.Awaiting(() => host.Send(HttpMethod.Get, "/boom", "application/json")).Should().ThrowAsync<InvalidOperationException>();
	}

	[Test]
	public async Task The_page_is_in_the_apps_layout()
	{
		await using var host = await Start(layout: true);

		using var response = await host.Send(HttpMethod.Get, "/nosuch", "text/html");

		(await response.Content.ReadAsStringAsync()).Should().Contain("data-layout=\"shell\"").And.Contain("Page not found");
	}

	[Test]
	public async Task A_page_of_your_own_replaces_it_and_is_given_the_status()
	{
		await using var host = await Start(layout: true);
		host.Views.ErrorPage = (model, _) => new(new PageView(Views.OwnError.Create(model), model));

		using var missing = await host.Send(HttpMethod.Get, "/nosuch", "text/html");
		using var boom = await host.Send(HttpMethod.Get, "/boom", "text/html");

		(await missing.Content.ReadAsStringAsync()).Should().Contain("<main id=\"own-error\">404: Page not found</main>").And.Contain("data-layout=\"shell\"");
		(await boom.Content.ReadAsStringAsync()).Should().Contain("500: Something went wrong");
		((int)boom.StatusCode).Should().Be(500);
	}
}
