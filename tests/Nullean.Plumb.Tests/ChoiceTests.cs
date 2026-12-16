using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>Radios, and groups of checkboxes for a list of choices and a <c>[Flags]</c> enum.</summary>
public class ChoiceTests
{
	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	// the group of inputs with this name, as a browser would see them
	private static string[] Inputs(string page, string name) =>
		[.. Regex.Matches(page, "<input [^>]*>").Select(m => m.Value).Where(tag => tag.Contains($" name=\"{name}\"", StringComparison.Ordinal))];

	private static string[] Checked(string page, string name) =>
		[
			.. Inputs(page, name)
				.Where(tag => tag.Contains(" checked", StringComparison.Ordinal))
				.Select(tag => Regex.Match(tag, " value=\"([^\"]*)\"").Groups[1].Value)
		];

	// a form as a browser sends it back, with the choices of this test and the rest of what the page showed
	private static (string, string)[] Posted(params (string Name, string Value)[] choices) =>
		[("Email", "ada@example.test"), ("Password", ""), ("Pin", ""), ("Born", "1990-03-04"), ("Left", ""), ("Experience", "7"), ("Unsure", ""), .. choices];

	[Test]
	public async Task A_hinted_enum_is_radios_in_a_labelled_group()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/accounts/1/edit");

		page.Should().Contain("<fieldset id=\"plan\" class=\"choices\" aria-describedby=\"plan-error\"><legend>Plan</legend>");
		page.Should().Contain("<label><input type=\"radio\" name=\"Plan\" value=\"Business\"> Business</label>");
		Inputs(page, "Plan").Should().HaveCount(3).And.OnlyContain(tag => tag.Contains("type=\"radio\"", StringComparison.Ordinal));
		Checked(page, "Plan").Should().Equal("Team");
		page.Should().NotContain("<select id=\"plan\"");
	}

	[Test]
	public async Task A_nullable_enum_has_a_radio_for_none_and_it_is_the_one_checked_when_nothing_is_set()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/accounts/1/edit");

		Inputs(page, "Fallback").Should().HaveCount(4);
		Checked(page, "Fallback").Should().Equal("");
		page.Should().Contain("<input type=\"radio\" name=\"Fallback\" value=\"\" checked> (none)");
	}

	[Test]
	public async Task A_chosen_radio_is_saved_and_a_nullable_one_can_be_cleared()
	{
		await using var host = await Host.Start();

		using var set = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Plan", "Business"), ("Fallback", "Free")));
		set.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Plan.Should().Be(Plan.Business);
		host.Accounts.Stored.Fallback.Should().Be(Plan.Free);

		using var cleared = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Plan", "Business"), ("Fallback", "")));
		cleared.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Fallback.Should().BeNull();
	}

	[Test]
	public async Task A_radio_that_is_not_a_member_is_refused_with_the_form_and_its_choices()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Plan", "Platinum")));

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		var page = await response.Content.ReadAsStringAsync();
		Inputs(page, "Plan").Should().HaveCount(3);
		page.Should().Contain("<span id=\"plan-error\" class=\"field-error\" role=\"alert\">That is not a valid value.</span>");
		host.Accounts.Stored.Plan.Should().Be(Plan.Team);
	}

	[Test]
	public async Task A_flags_enum_is_a_group_of_checkboxes_for_each_flag_and_not_for_none_or_a_combination()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/accounts/1/edit");

		page.Should().Contain("<fieldset id=\"contact\" class=\"choices\" aria-describedby=\"contact-error\"><legend>Contact</legend>");
		Inputs(page, "Contact").Where(t => t.Contains("checkbox", StringComparison.Ordinal)).Should().HaveCount(3);
		Checked(page, "Contact").Should().Equal("Email");
		// the hidden input says the group was on the form, as nothing is sent for boxes left unchecked
		page.Should().Contain("<input type=\"hidden\" name=\"Contact\" value=\"\">");
		page.Should().NotContain("value=\"Everything\"").And.NotContain("value=\"None\"");
	}

	[Test]
	public async Task Checked_boxes_are_the_flags_that_are_set_and_none_checked_is_none()
	{
		await using var host = await Host.Start();

		using var some = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Contact", ""), ("Contact", "Phone"), ("Contact", "Post")));
		some.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Contact.Should().Be(Perk.Phone | Perk.Post);

		using var none = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Contact", ""), ("Extra", "")));
		none.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Contact.Should().Be(Perk.None);
		host.Accounts.Stored.Extra.Should().BeNull();
	}

	[Test]
	public async Task A_form_without_the_group_leaves_the_flags_as_they_were()
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Posted());

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Contact.Should().Be(Perk.Email);
		host.Accounts.Stored.Interests.Should().Equal("music");
	}

	[Test]
	[Arguments("Nope")]
	[Arguments("Email, Phone")]
	public async Task A_flag_that_is_not_one_box_of_the_group_is_refused_and_the_other_choices_are_shown_again(string flag)
	{
		await using var host = await Host.Start();

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Contact", flag), ("Interests", "film")));

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		var page = await response.Content.ReadAsStringAsync();
		Checked(page, "Contact").Should().Equal("Email");
		Checked(page, "Interests").Should().Equal("film");
	}

	[Test]
	public async Task A_list_with_choices_is_a_group_of_checkboxes_that_posts_a_list()
	{
		await using var host = await Host.Start();

		var page = await Page(host, "/accounts/1/edit");
		Inputs(page, "Interests").Where(t => t.Contains("checkbox", StringComparison.Ordinal)).Should().HaveCount(3);
		Checked(page, "Interests").Should().Equal("music");
		page.Should().Contain("<legend>Interests</legend>").And.NotContain("Interests.Index");

		using var response = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Interests", ""), ("Interests", "film"), ("Interests", "books")));
		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Interests.Should().Equal("film", "books");

		using var none = await host.Post("/accounts/1", "/accounts/1/edit", Posted(("Interests", "")));
		none.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Accounts.Stored.Interests.Should().BeEmpty();
	}

	[Test]
	public async Task A_choice_the_list_does_not_offer_is_refused_and_the_form_keeps_what_was_checked()
	{
		await using var host = await Host.Start();

		using var response = await host.Post(
			"/accounts/1",
			"/accounts/1/edit",
			Posted(("Interests", ""), ("Interests", "film"), ("Interests", "poison"), ("Born", "1991-05-06"))
		);

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		var page = await response.Content.ReadAsStringAsync();
		Checked(page, "Interests").Should().Equal("film");
		page.Should().Contain("<span id=\"interests-error\" class=\"field-error\" role=\"alert\">That is not a valid value.</span>");
		host.Accounts.Stored.Interests.Should().Equal("music");
	}

	[Test]
	public async Task A_form_rejected_for_another_reason_keeps_the_boxes_as_they_were_checked()
	{
		await using var host = await Host.Start();

		using var response = await host.Post(
			"/accounts/1",
			"/accounts/1/edit",
			Posted(("Born", "not a date"), ("Contact", ""), ("Contact", "Post"), ("Interests", ""), ("Interests", "books"), ("Plan", "Free"))
		);

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		var page = await response.Content.ReadAsStringAsync();
		Checked(page, "Contact").Should().Equal("Post");
		Checked(page, "Interests").Should().Equal("books");
		Checked(page, "Plan").Should().Equal("Free");
	}

	[Test]
	public async Task The_pages_that_show_the_value_name_the_choices()
	{
		await using var host = await Host.Start();
		await host.Post(
			"/accounts/1",
			"/accounts/1/edit",
			Posted(("Contact", ""), ("Contact", "Email"), ("Contact", "Post"), ("Interests", ""), ("Interests", "books"), ("Interests", "film"))
		);

		var show = await Page(host, "/accounts/1");

		show.Should().Contain("<dd>Email, Post</dd>").And.Contain("<dd>books, film</dd>").And.Contain("<dd>Team</dd>");
	}

	[Test]
	public async Task A_group_is_wired_for_a_check_as_it_is_filled_in_on_each_box()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/accounts/1/edit");

		Inputs(page, "Contact")
			.Where(t => t.Contains("checkbox", StringComparison.Ordinal))
			.Should()
			.OnlyContain(t => t.Contains("hx-post=\"/accounts/1/_validate?field=Contact\"", StringComparison.Ordinal));
	}

	[Test]
	public async Task The_search_form_offers_the_choices_of_a_list_and_the_flags_of_an_enum()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/books?Genre=poetry&Access=Read,Admin");

		page.Should().Contain("<fieldset class=\"choices\"><legend>Genre</legend>");
		Checked(page, "Genre").Should().Equal("poetry");
		Inputs(page, "Access").Should().HaveCount(3);
		Checked(page, "Access").Should().Equal("Read", "Admin");
		// a list with no choices to offer still has no input
		page.Should().NotContain("name=\"Tag\"");
		host.Books.Asked!.Genre.Should().Equal("poetry");
		host.Books.Asked.Access.Should().Be(Access.Read | Access.Admin);
	}

	[Test]
	public async Task Repeated_keys_are_one_set_of_flags_and_a_name_that_is_not_a_flag_is_refused()
	{
		await using var host = await Host.Start(htmx: true);

		var ok = await Page(host, "/books?Access=Read&Access=Write");
		Checked(ok, "Access").Should().Equal("Read", "Write");
		host.Books.Asked!.Access.Should().Be(Access.Read | Access.Write);

		using var request = new HttpRequestMessage(HttpMethod.Get, "/books?Access=Root");
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		response.StatusCode.Should().NotBe(HttpStatusCode.OK);
	}

	[Test]
	public async Task Radio_and_group_kinds_are_known_to_the_form_description()
	{
		await using var host = await Host.Start();

		var fields = host.Views.Find<Account>()!.Fields.ToDictionary(f => f.Name);

		fields["Plan"].Kind.Should().Be(InputKind.Radio);
		fields["Contact"].Kind.Should().Be(InputKind.CheckboxGroup);
		fields["Interests"].Kind.Should().Be(InputKind.CheckboxGroup);
		fields["Contact"].Options.Should().Equal("Email", "Phone", "Post");
		fields["Interests"].Options.Should().Equal("books", "music", "film");
	}
}
