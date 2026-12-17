using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>Deleting from the show page asks first, in a popover that needs no script.</summary>
public sealed class PopoverTests
{
	private static async Task<string> Show(Host host)
	{
		using var response = await host.Send(HttpMethod.Get, "/memos/1", "text/html");
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task The_delete_button_opens_a_popover_that_holds_the_form_and_the_version()
	{
		await using var host = await Host.Start();

		var html = await Show(host);

		html.Should().Contain("<button type=\"button\" class=\"btn btn-danger\" popovertarget=\"plumb-delete\">Delete</button>");
		var popover = Regex
			.Match(html, "<div id=\"plumb-delete\" popover role=\"alertdialog\"[^>]*>(.*?)</div></div>", RegexOptions.Singleline)
			.Groups[1]
			.Value;
		popover.Should().Contain("Delete Draft?").And.Contain("action=\"/memos/1/delete\"").And.Contain("name=\"_version\" value=\"1\"");
		popover.Should().Contain("name=\"__RequestVerificationToken\"").And.Contain("popovertargetaction=\"hide\"");
	}

	[Test]
	public async Task The_form_in_the_popover_deletes_and_the_confirm_page_is_still_there()
	{
		await using var host = await Host.Start();

		using var confirm = await host.Send(HttpMethod.Get, "/memos/1/delete", "text/html");
		using var deleted = await host.Post("/memos/1/delete", "/memos/1", ("_version", "1"));

		confirm.StatusCode.Should().Be(HttpStatusCode.OK);
		deleted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		using var gone = await host.Send(HttpMethod.Get, "/memos/1", "application/json");
		gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_module_that_cannot_be_deleted_has_no_button()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/widgets/1", "text/html");

		(await response.Content.ReadAsStringAsync()).Should().NotContain("plumb-delete");
	}
}
