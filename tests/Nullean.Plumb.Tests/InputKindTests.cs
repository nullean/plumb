using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>Passwords, sliders, dates and email addresses, as annotations ask for them.</summary>
public class InputKindTests
{
	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	private static string Control(string form, string name) =>
		Regex
			.Matches(form, "<(input|select|textarea) [^>]*>")
			.Select(m => m.Value)
			.Single(tag => tag.Contains($" name=\"{name}\"", StringComparison.Ordinal) && !tag.Contains("type=\"hidden\"", StringComparison.Ordinal));

	// the whole form as a browser would send it back, with nothing typed into the password inputs
	private static (string, string)[] Unchanged(params (string Name, string Value)[] changes)
	{
		(string Name, string Value)[] fields =
		[
			("Email", "ada@example.test"),
			("Password", ""),
			("Pin", ""),
			("Born", "1990-03-04"),
			("Left", ""),
			("Experience", "7"),
			("Unsure", "")
		];
		return [.. fields.Where(f => changes.All(c => c.Name != f.Name)), .. changes];
	}

	[Test]
	public async Task Each_annotation_picks_its_input()
	{
		await using var host = await Host.Start();

		var form = await Page(host, "/accounts/1/edit");

		Control(form, "Email").Should().Contain("type=\"email\"");
		Control(form, "Password").Should().Contain("type=\"password\"").And.Contain("autocomplete=\"new-password\"").And.Contain("minlength=\"8\"");
		Control(form, "Born").Should().Contain("type=\"date\"").And.Contain("value=\"1990-03-04\"");
		Control(form, "Experience").Should().Contain("type=\"range\" step=\"1\"").And.Contain("min=\"0\" max=\"10\"").And.Contain("value=\"7\"");
		Control(form, "Unsure").Should().Contain("type=\"number\"");
		form.Should().NotContain("name=\"Code\"");
	}

	[Test]
	public async Task A_browser_is_told_what_it_can_fill_in_and_which_keyboard_to_show()
	{
		await using var host = await Host.Start();

		var form = await Page(host, "/accounts/1/edit");

		Control(form, "Email").Should().Contain("autocomplete=\"email\"");
		Control(form, "Unsure").Should().Contain("inputmode=\"numeric\"");
		Control(form, "Experience").Should().NotContain("inputmode");
	}

	[Test]
	[Arguments("/accounts/1/edit")]
	[Arguments("/accounts/1")]
	[Arguments("/accounts")]
	public async Task A_stored_password_is_in_no_page(string path)
	{
		await using var host = await Host.Start();

		var page = await Page(host, path);

		page.Should().NotContain("correct horse").And.NotContain("1234").And.Contain("ada@example.test");
	}

	[Test]
	public async Task A_typed_password_is_not_written_back_when_the_form_is_rejected()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Unchanged(("Password", "hunter22222"), ("Born", "not a date")));

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		(await response.Content.ReadAsStringAsync()).Should().NotContain("hunter22222");
	}

	[Test]
	public async Task A_blank_password_keeps_the_stored_one_and_nothing_else_changes()
	{
		await using var host = await Host.Start();
		var before = host.Accounts.Stored;

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Unchanged());

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Should().Be(before);
	}

	[Test]
	public async Task A_typed_password_replaces_the_stored_one()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Unchanged(("Password", "battery staple"), ("Born", "1991-05-06")));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Password.Should().Be("battery staple");
		// the day changed; the time a date input cannot show did not
		host.Accounts.Stored.Born.Should().Be(new DateTime(1991, 5, 6, 13, 45, 0));
	}

	// whatever a page of the app's own does with the fields, there is nothing to show
	[Test]
	public async Task A_password_field_has_no_value_to_give()
	{
		await using var host = await Host.Start();

		var fields = host.Views.Find<Account>()!.Fields.Where(f => f.Name is "Password" or "Pin").ToArray();

		fields.Should().HaveCount(2).And.OnlyContain(f => f.Kind == InputKind.Password && f.Value(host.Accounts.Stored) == null);
	}

	[Test]
	public async Task A_password_is_insisted_on_only_for_something_new()
	{
		await using var host = await Host.Start();

		Control(await Page(host, "/accounts/new"), "Password").Should().Contain(" required ");
		Control(await Page(host, "/accounts/1/edit"), "Password").Should().NotContain(" required ");
	}
}
