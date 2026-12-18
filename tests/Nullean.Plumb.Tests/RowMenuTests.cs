using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A list row's actions in a popover: each row offers what its own item allows, and a delete goes through the confirm page.</summary>
public sealed class RowMenuTests
{
	private static async Task<(System.Net.HttpStatusCode Status, string Body)> Read(Host host, string path, string accept)
	{
		using var response = await host.Send(HttpMethod.Get, path, accept);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	private static string[] Rows(string page) => page.Split("<tr>", StringSplitOptions.RemoveEmptyEntries).Skip(2).ToArray();

	[Test]
	public async Task Each_row_has_a_menu_of_what_its_own_item_allows()
	{
		await using var host = await Host.Start();

		var (_, page) = await Read(host, "/issues/", "text/html");
		var rows = Rows(page);

		rows.Should().HaveCount(2);
		rows[0].Should().Contain("popovertarget=\"plumb-row-0\"").And.Contain("id=\"plumb-row-0\" popover");
		rows[0].Should().Contain("href=\"/issues/1/edit\"").And.Contain("action=\"/issues/1/close\"").And.Contain("href=\"/issues/1/delete\"");
		rows[1].Should().Contain("id=\"plumb-row-1\" popover").And.Contain("href=\"/issues/2/delete\"");
		// the closed issue's When refuses both, so the menu does not offer them
		rows[1].Should().NotContain("/issues/2/edit").And.NotContain("/issues/2/close");
		page.Should().Contain("<span class=\"visually-hidden\">Actions</span>");
	}

	[Test]
	public async Task A_delete_in_the_menu_is_the_link_to_the_confirm_page_and_that_page_answers()
	{
		await using var host = await Host.Start();

		var (confirm, page) = await Read(host, "/issues/1/delete", "text/html");

		confirm.Should().Be(System.Net.HttpStatusCode.OK);
		page.Should().Contain("Delete");
	}

	[Test]
	public async Task A_list_with_nothing_to_do_to_a_row_has_no_menu_column()
	{
		await using var host = await Host.Start();

		var (_, page) = await Read(host, "/articles/", "text/html");

		page.Should().NotContain("popovertarget=\"plumb-row-").And.NotContain(">Actions<");
	}
}
