using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>What <c>[Display]</c> says beyond the label: help, a hint, a group and where a field goes.</summary>
public sealed class DisplayTests
{
	private static async Task<string> Form(Host host)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/profiles/1/edit");
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	private static string Control(string form, string name) =>
		Regex.Matches(form, "<(input|select|textarea) [^>]*>").Select(m => m.Value).First(tag => tag.Contains($" name=\"{name}\"", StringComparison.Ordinal));

	[Test]
	public async Task Description_is_help_text_tied_to_its_input()
	{
		await using var host = await Host.Start();

		var form = await Form(host);

		form.Should().Contain("<small id=\"bio-help\" class=\"field-help\">Shown on your page.</small>");
		Control(form, "Bio").Should().Contain("aria-describedby=\"bio-error bio-help\"");
		Control(form, "Plain").Should().Contain("aria-describedby=\"plain-error\"").And.NotContain("plain-help");
		form.Should().NotContain("id=\"plain-help\"");
	}

	[Test]
	public async Task Help_text_is_encoded()
	{
		await using var host = await Host.Start();

		var form = await Form(host);

		form.Should().Contain("What others see: &lt;b&gt;keep it short&lt;/b&gt; &amp; friendly.").And.NotContain("<b>keep it short</b>");
	}

	[Test]
	public async Task Prompt_is_the_placeholder_of_a_text_input_only()
	{
		await using var host = await Host.Start();

		var form = await Form(host);

		Control(form, "Nick").Should().Contain("placeholder=\"ada\"");
		Control(form, "Mail").Should().Contain("placeholder=\"you@example.test\"");
		Control(form, "Plain").Should().NotContain("placeholder");
	}

	[Test]
	public async Task A_label_comes_from_Name_and_help_goes_with_any_input()
	{
		await using var host = await Host.Start();

		var form = await Form(host);

		form.Should().Contain(">Nickname</label>");
		form
			.Should()
			.Contain("<small id=\"drink-help\" class=\"field-help\">Pick one.</small>")
			.And
			.Contain("class=\"choices\" aria-describedby=\"drink-error drink-help\"");
	}

	[Test]
	public async Task Neighbours_with_the_same_group_share_a_fieldset_with_a_legend()
	{
		await using var host = await Host.Start();

		var form = await Form(host);

		var contact = Regex.Match(form, "<fieldset class=\"group\"><legend>Contact</legend>(.*?)</fieldset>", RegexOptions.Singleline).Groups[1].Value;
		contact.Should().Contain("name=\"Nick\"").And.Contain("name=\"Mail\"").And.NotContain("name=\"Bio\"");
		Regex.Matches(form, "<legend>Contact</legend>").Count.Should().Be(1);
		form.Should().Contain("<fieldset class=\"group\"><legend>Taste</legend>");
	}

	[Test]
	public async Task Order_puts_a_field_first_and_the_rest_keep_their_order()
	{
		await using var host = await Host.Start();

		var form = await Form(host);
		var names = Regex
			.Matches(form, "<(?:input|select|textarea) [^>]*name=\"([A-Za-z]+)\"")
			.Select(m => m.Groups[1].Value)
			.Where(n => n != "__RequestVerificationToken")
			.Distinct()
			.ToArray();

		names.Should().Equal("Alpha", "Zeta", "Nick", "Mail", "Bio", "Plain", "Drink");
	}
}
