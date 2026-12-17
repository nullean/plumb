using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

public sealed class LlmsTxtTests
{
	[Test]
	public async Task It_lists_what_anyone_may_read_and_nothing_that_needs_a_policy_or_is_a_form()
	{
		await using var host = await Host.Start();

		var response = await host.Client.GetAsync("/llms.txt");
		var text = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
		text.Should().StartWith("# Plumb tests\n\n> Every module of the test host.\n");
		text.Should().Contain("## WidgetsModule\n").And.Contain("- [/widgets/](/widgets/)\n").And.Contain("- [/widgets/{id}](/widgets/{id})\n");
		text.Should().NotContain("/widgets/new").And.NotContain("/edit").And.NotContain("/delete").And.NotContain("/_validate");
	}

	[Test]
	public async Task A_module_that_needs_a_signed_in_user_is_not_named()
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson().Group<WidgetsModule>(g => g.RequireAuthorization());
		await using var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapModules();
		_ = app.MapLlmsTxt("Closed");
		await app.StartAsync();

		var text = await app.GetTestClient().GetStringAsync("/llms.txt");

		text.Should().Contain("## MemosModule").And.NotContain("WidgetsModule").And.NotContain("/widgets");
	}

	[Test]
	public async Task A_title_that_is_not_one_line_is_refused_when_mapped()
	{
		await Task.CompletedTask;
		var builder = WebApplication.CreateBuilder();
		var app = builder.Build();

		var multiline = () => app.MapLlmsTxt("one\n# two");
		var empty = () => app.MapLlmsTxt(" ");
		var summary = () => app.MapLlmsTxt("ok", "a\r\nb");

		multiline.Should().Throw<ArgumentException>();
		empty.Should().Throw<ArgumentException>();
		summary.Should().Throw<ArgumentException>();
	}

	[Test]
	public async Task Whatever_the_one_line_title_is_it_is_the_only_heading()
	{
		var line = Gen.Char["abc XYZ-#>[]()"].List[1, 20].Select(c => string.Concat(c).Trim()).Where(t => t.Length > 0);

		await line.SampleAsync(
			async title =>
			{
				var builder = WebApplication.CreateBuilder();
				_ = builder.WebHost.UseTestServer();
				await using var app = builder.Build();
				_ = app.MapLlmsTxt(title, title);
				await app.StartAsync();

				var text = await app.GetTestClient().GetStringAsync("/llms.txt");

				text.Split('\n').Count(l => l.StartsWith("# ", StringComparison.Ordinal)).Should().Be(1);
				text.Should().StartWith("# " + title + "\n");
			},
			iter: 50
		);
	}
}
