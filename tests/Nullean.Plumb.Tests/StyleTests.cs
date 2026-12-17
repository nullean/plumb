using System.Net;
using System.Text.RegularExpressions;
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

	private static async Task<string> Page(Host host, string path = "/books")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task A_page_with_no_styles_of_the_apps_has_Plumbs()
	{
		await using var host = await Host.Start();

		(await Page(host)).Should().MatchRegex("<link rel=\"stylesheet\" href=\"/_plumb/styles\\.[0-9a-f]{16}\\.css\">");
	}

	private static async Task<string> SheetOf(Host host) => await (await host.Client.GetAsync(SheetPath(await Page(host)))).Content.ReadAsStringAsync();

	private static string SheetPath(string page) => Regex.Match(page, "href=\"(/_plumb/styles\\.[0-9a-f]+\\.css)\"").Groups[1].Value;

	[Test]
	public async Task The_sheet_is_a_file_a_browser_keeps_for_good()
	{
		await using var host = await Host.Start();

		using var response = await host.Client.GetAsync(SheetPath(await Page(host)));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/css");
		response.Headers.CacheControl!.ToString().Should().Contain("immutable").And.Contain("max-age=31536000");
		(await response.Content.ReadAsStringAsync()).Should().StartWith("@layer plumb {");
	}

	[Test]
	public async Task The_sheet_respects_what_the_person_asked_their_system_for()
	{
		await using var host = await Host.Start();

		var sheet = await SheetOf(host);

		sheet.Should().Contain("@media (prefers-reduced-motion: reduce)").And.Contain("@media (forced-colors: active)");
		sheet.Should().Contain("input:user-invalid").And.Contain("field-sizing: content").And.Contain("text-wrap: balance");
	}

	[Test]
	public async Task The_sheet_uses_logical_properties_so_right_to_left_pages_work()
	{
		await using var host = await Host.Start();

		var sheet = await SheetOf(host);

		sheet.Should().NotMatchRegex("(margin|padding|border)-(left|right)|text-align:\\s*(left|right)");
	}

	[Test]
	public async Task Another_address_than_the_sheets_is_not_answered_with_it()
	{
		await using var host = await Host.Start();

		using var response = await host.Client.GetAsync("/_plumb/styles.0000000000000000.css");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_page_under_a_policy_of_self_has_nothing_inline_to_block()
	{
		await using var host = await Host.Start(htmx: true);

		foreach (var path in new[] { "/books", "/books/new", "/books/1/edit", "/books/1" })
		{
			var page = await Page(host, path);

			// default-src 'self' blocks every <style>, <script> without src, style="" and on…="" it finds
			page.Should().NotMatchRegex("<style[\\s>]", path).And.NotMatchRegex("<script(?![^>]*\\ssrc=)[^>]*>", path);
			page.Should().NotMatchRegex("<[^>]+\\sstyle=", path).And.NotMatchRegex("<[^>]+\\son[a-z]+=", path);
			page.Should().NotContain("javascript:", path);
			// and what it links to is the app's own
			Regex.Matches(page, "(?:href|src)=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Where(u => u.Contains("://")).Should().BeEmpty(path);
		}
	}

	[Test]
	public async Task A_hidden_element_stays_hidden()
	{
		await using var host = await Host.Start();

		var page = await SheetOf(host);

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

		(await Page(host)).Should().NotContain("/_plumb/styles.");
	}

	[Test]
	public async Task A_script_in_the_head_is_not_a_style()
	{
		await using var host = await Host.Start(head: new Sheet("<script src=\"/app.js\"></script>"));

		(await Page(host)).Should().Contain("/_plumb/styles.");
	}

	[Test]
	public async Task They_can_be_turned_off()
	{
		await using var host = await Host.Start(styles: false);

		(await Page(host)).Should().NotContain("<style").And.NotContain("/_plumb/styles.");
	}
}
