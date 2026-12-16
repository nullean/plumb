using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Views = Fixtures.Views;

namespace Nullean.Plumb.Tests;

/// <summary>The links a layout renders from <c>PlumbNav()</c> and <c>PlumbBreadcrumbs()</c>.</summary>
public sealed partial class NavigationTests
{
	private sealed record Link(string Title, string Href, bool Current);

	private static async Task<Host> Start(string prefix = "", string? pathBase = null)
	{
		var host = await Host.Start(json: false, prefix: prefix, pathBase: pathBase);
		host.Views.Layout = (page, _) => new(Views.Navigated.Create(page));
		return host;
	}

	private static async Task<string> Get(Host host, string path)
	{
		using var response = await host.Client.GetAsync(path);
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		return await response.Content.ReadAsStringAsync();
	}

	private static List<Link> Links(string html, string container)
	{
		var inside = Regex.Match(html, $"<{container}[^>]*>(.*?)</{container}>", RegexOptions.Singleline).Groups[1].Value;
		return [.. Anchor().Matches(inside).Select(m => new Link(m.Groups[3].Value, m.Groups[1].Value, m.Groups[2].Success))];
	}

	[GeneratedRegex("""<a href="([^"]*)"( aria-current="page")?>([^<]*)</a>""")]
	private static partial Regex Anchor();

	[Test]
	public async Task Every_module_with_a_list_is_a_link_titled_by_its_plural_ordered_and_hidden_as_it_says()
	{
		await using var host = await Start();

		var nav = Links(await Get(host, "/widgets"), "nav");

		nav.Select(l => l.Title).Should().StartWith("Start here").And.EndWith("Stacks");
		nav.Should().Contain(new Link("Widgets", "/widgets", true)).And.Contain(new Link("Stacks", "/racks", false));
		nav.Select(l => l.Title).Should().NotContain(["Cellars", "Hatches", "Rack books", "Basket lines"]);
	}

	[Test]
	[Arguments("/racks", "Stacks")]
	[Arguments("/racks/1", "Stacks")]
	[Arguments("/racks/1/books", "Stacks")]
	[Arguments("/widgets/1", "Widgets")]
	public async Task The_module_the_request_is_in_is_the_only_one_current(string path, string title)
	{
		await using var host = await Start();

		var nav = Links(await Get(host, path), "nav");

		nav.Where(l => l.Current).Select(l => l.Title).Should().Equal(title);
	}

	[Test]
	public async Task A_route_prefix_and_a_path_base_are_in_every_link_and_the_current_one_is_still_found()
	{
		await using var host = await Start("/api", "/app");

		var html = await Get(host, "/app/api/racks/1/books/10");

		Links(html, "nav").Should().Contain(new Link("Stacks", "/app/api/racks", true));
		Links(html, "ol").Select(l => l.Href).Should().Equal("/app/api/racks", "/app/api/racks/1", "/app/api/racks/1/books", "/app/api/racks/1/books/10");
	}

	[Test]
	public async Task A_page_of_a_module_under_a_record_has_that_record_and_its_own_list_in_the_breadcrumbs()
	{
		await using var host = await Start();

		var crumbs = Links(await Get(host, "/racks/1/books/10"), "ol");

		crumbs.Should().Equal(
			new Link("Stacks", "/racks", false),
			new Link("1", "/racks/1", false),
			new Link("Rack books", "/racks/1/books", false),
			new Link("Rack books", "/racks/1/books/10", true)
		);
	}

	[Test]
	public async Task The_list_of_a_module_is_the_current_breadcrumb_and_a_page_without_a_module_has_none()
	{
		await using var host = await Start();

		Links(await Get(host, "/racks"), "ol").Should().Equal(new Link("Stacks", "/racks", true));
		Links(await Get(host, "/racks/2/books"), "ol").Select(l => (l.Title, l.Current)).Should().Equal(("Stacks", false), ("2", false), ("Rack books", true));
	}
}
