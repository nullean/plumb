using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>What the inputs of a form ask a browser to check, from the annotations of what they edit.</summary>
public class ValidationAttributeTests
{
	private static async Task<string> Form(string path = "/signups/1/edit")
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	// the tag of the input, select or textarea with this name
	private static string Control(string form, string name) =>
		Regex
			.Matches(form, "<(input|select|textarea) [^>]*>")
			.Select(m => m.Value)
			.Single(tag => tag.Contains($" name=\"{name}\"", StringComparison.Ordinal) && !tag.Contains("type=\"hidden\"", StringComparison.Ordinal));

	[Test]
	public async Task Lengths_and_a_requirement_are_written_on_the_input()
	{
		var form = await Form();

		Control(form, "Nickname").Should().Contain(" required minlength=\"2\" maxlength=\"20\"");
		Control(form, "Note").Should().Contain("maxlength=\"100\"").And.Contain("aria-required=\"true\"").And.NotContain(" required ");
	}

	[Test]
	public async Task A_pattern_is_written_as_a_browser_reads_it_or_not_at_all()
	{
		var form = await Form();

		Control(form, "Handle").Should().Contain("pattern=\"[a-z_\\-]&#x2B;\"");
		Control(form, "Motto").Should().NotContain("pattern");
	}

	[Test]
	public async Task A_range_bounds_a_number_and_a_whole_number_steps_by_one()
	{
		var form = await Form();

		Control(form, "Rating").Should().Contain("step=\"1\"").And.Contain("min=\"1\" max=\"5\"");
		// a browser counts steps from min, so a whole number's bounds are whole
		Control(form, "Seats").Should().Contain("min=\"1\" max=\"9\"");
		Control(form, "Hours").Should().Contain("step=\"any\"").And.Contain("min=\"0.5\" max=\"9.5\"");
	}

	[Test]
	public async Task A_box_is_not_required_to_be_checked()
	{
		var form = await Form();

		Control(form, "Agreed").Should().NotContain(" required ");
	}

	[Test]
	[Arguments("Sponsor.Name")]
	[Arguments("Referees[0].Name")]
	public async Task What_may_be_left_blank_as_a_whole_does_not_insist(string name)
	{
		var form = await Form();

		Control(form, name).Should().Contain("aria-required=\"true\"").And.NotContain(" required ");
	}

	[Test]
	public async Task The_rules_of_a_row_still_hold_for_what_is_typed_in_it()
	{
		var form = await Form();

		Control(form, "Referees[0].Name").Should().Contain("maxlength=\"40\"");
	}
}
