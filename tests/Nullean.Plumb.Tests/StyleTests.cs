using AwesomeAssertions;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Tests;

/// <summary>What a page looks like before the app has styled anything.</summary>
public class StyleTests
{
	private sealed class Sheet(string html) : IHeadContent
	{
		public IHtmlContent Render(HttpContext context) => new HtmlString(html);
	}

	private static async Task<string> Page(Host host)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/books");
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task A_page_with_no_styles_of_the_apps_has_Plumbs()
	{
		await using var host = await Host.Start();

		(await Page(host)).Should().Contain("<style>@layer plumb {");
	}

	[Test]
	public async Task A_hidden_element_stays_hidden()
	{
		await using var host = await Host.Start();

		var page = await Page(host);

		// a form's hidden submit button has to lose to the button rule, which sets display, so the rule comes after it
		page.Should().Contain("[hidden] { display: none; }");
		page
			.IndexOf("[hidden] { display: none; }", StringComparison.Ordinal)
			.Should()
			.BeGreaterThan(page.IndexOf("button, .btn { display: inline-block;", StringComparison.Ordinal));
	}

	[Test]
	[Arguments("<link rel=\"stylesheet\" href=\"/app.css\">")]
	[Arguments("<STYLE>body{}</STYLE>")]
	public async Task An_app_that_brings_styles_to_the_head_gets_none(string head)
	{
		await using var host = await Host.Start(head: new Sheet(head));

		(await Page(host)).Should().NotContain("@layer plumb");
	}

	[Test]
	public async Task A_script_in_the_head_is_not_a_style()
	{
		await using var host = await Host.Start(head: new Sheet("<script src=\"/app.js\"></script>"));

		(await Page(host)).Should().Contain("@layer plumb");
	}

	[Test]
	public async Task They_can_be_turned_off()
	{
		await using var host = await Host.Start(styles: false);

		(await Page(host)).Should().NotContain("<style");
	}
}
