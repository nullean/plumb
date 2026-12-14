using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Nullean.Plumb.Html;
using RazorSlices;
using Views = Fixtures.Views;

namespace Nullean.Plumb.Tests;

/// <summary>A page that brings its own chain of layouts from another assembly, and Plumb's own layouts around the rest.</summary>
public sealed class LayoutTests
{
	// the widget's page is one with a section layout inside a chrome layout
	private static async Task<Host> Nested(IHeadContent? head = null)
	{
		var host = await Host.Start(json: false, head: head);
		host.Views.Add(host.Views.Find<Widget>()! with { ShowPage = (model, _) => Shown(Views.Nested.Create(model.Item.Name), model) });
		return host;
	}

	private static ValueTask<PageView> Shown(RazorSlice slice, object model) => new(new PageView(slice, model));

	private static ValueTask<RazorSlice> Shell(Page page, HttpContext context) => new(Views.Shell.Create(page));

	private static async Task<string> Get(Host host, string path, params (string Name, string Value)[] headers)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		foreach (var (name, value) in headers)
			request.Headers.Add(name, value);
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	private static string[] Layouts(string html) => [.. Regex.Matches(html, "data-layout=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];

	[Test]
	public async Task A_page_with_layouts_of_its_own_is_rendered_in_them_and_no_other()
	{
		await using var host = await Nested();

		var html = await Get(host, "/widgets/1");

		Layouts(html).Should().Equal("chrome", "section");
		html.Should().Contain("<meta name=\"page\" content=\"First\">").And.Contain("<main>First</main>");
		Regex.Matches(html, "<!DOCTYPE html>").Should().ContainSingle();
	}

	private sealed class Stylesheet : IHeadContent
	{
		public IHtmlContent Render(HttpContext context) => new HtmlString("<link rel=\"stylesheet\" href=\"/app.css\">");
	}

	[Test]
	[Arguments("own layouts")]
	[Arguments("plumb's layout")]
	public async Task What_every_page_needs_in_its_head_is_there_in_either_kind_of_layout(string layout)
	{
		await using var host = layout == "own layouts" ? await Nested(new Stylesheet()) : await Host.Start(json: false, head: new Stylesheet());

		var html = await Get(host, "/widgets/1");

		html.Should().Contain("htmx-config").And.Contain("href=\"/app.css\"");
	}

	[Test]
	public async Task A_fragment_of_such_a_page_has_no_layout()
	{
		await using var host = await Nested();

		var html = await Get(host, "/widgets/1", ("HX-Request", "true"));

		html.Trim().Should().Be("<main>First</main>");
	}

	[Test]
	public async Task A_common_layout_can_sit_in_a_chrome_layout()
	{
		await using var host = await Host.Start(json: false);
		host.Views.Layout = Shell;

		var html = await Get(host, "/widgets/1");

		Layouts(html).Should().Equal("chrome", "shell");
		html.Should().Contain("First").And.Contain("<title>Widgets</title>");
	}

	[Test]
	public async Task A_module_layout_is_used_for_that_modules_pages_the_default_and_not_found_ones_too()
	{
		await using var host = await Host.Start(json: false);
		host.Views.Layout = Shell;
		host.Views.AddLayout(typeof(WidgetsModule), (page, _) => new(Views.Framed.Create(page)));

		Layouts(await Get(host, "/widgets/1")).Should().Equal("chrome", "module");
		Layouts(await Get(host, "/widgets/404")).Should().Equal("chrome", "module");
		Layouts(await Get(host, "/books")).Should().Equal("chrome", "shell");
	}

	[Test]
	[Arguments("nested", "chrome,section")]
	[Arguments("common", "chrome,shell")]
	[Arguments("built in", "")]
	public async Task A_notice_is_shown_once_in_the_page_after_a_change(string layout, string layouts)
	{
		await using var host = layout == "nested" ? await Nested() : await Host.Start(json: false);
		if (layout == "common")
			host.Views.Layout = Shell;
		var (location, cookie) = await CreateWithAWarning(host);

		var html = await Get(host, location, ("Cookie", cookie));

		Regex.Matches(html, "class=\"notices\"").Should().ContainSingle();
		html.Should().Contain("That is a lot of widgets.");
		Layouts(html).Should().Equal(layouts.Split(',', StringSplitOptions.RemoveEmptyEntries));
	}

	[Test]
	public async Task A_notice_is_in_a_fragment_of_a_page_with_layouts_of_its_own()
	{
		await using var host = await Nested();
		var (location, cookie) = await CreateWithAWarning(host);

		var html = await Get(host, location, ("Cookie", cookie), ("HX-Request", "true"));

		html.Should().Contain("That is a lot of widgets.").And.Contain("<main>Many</main>").And.NotContain("data-layout");
	}

	// LeafletsModule, its pages, its layout and both composers are all in the other assembly; nothing here registers them
	[Test]
	public async Task A_librarys_module_is_shown_with_the_librarys_pages_composers_and_layout()
	{
		await using var host = await Host.Start(json: false);

		var show = await Get(host, "/leaflets/1");
		var missing = await Get(host, "/leaflets/2");

		Layouts(show).Should().Equal("chrome", "section");
		show.Should().Contain("<title>Welcome</title>").And.Contain("<main>Welcome</main>");
		Layouts(missing).Should().Equal("chrome", "library");
	}

	[Test]
	public async Task The_apps_page_wins_over_the_librarys()
	{
		await using var host = await Host.Start(json: false);

		var list = await Get(host, "/leaflets");

		list.Should().Contain("data-page=\"app-list\"").And.NotContain("library-list");
		Layouts(list).Should().Equal("chrome", "library");
	}

	private static async Task<(string Location, string Cookie)> CreateWithAWarning(Host host)
	{
		using var posted = await host.Post("/widgets", "/widgets/new", ("Name", "Many"), ("Quantity", "100"), ("Colour", "Red"));
		var cookie = posted.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("plumb.notices=", StringComparison.Ordinal)).Split(';')[0];
		return (posted.Headers.Location!.ToString(), cookie);
	}
}
