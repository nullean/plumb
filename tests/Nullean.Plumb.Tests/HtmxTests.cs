using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A page that puts attributes of its own on what the helpers write.</summary>
public sealed class DressedPage : Slice<FormModel<Signup>>
{
	public override Task ExecuteAsync()
	{
		using var f = BeginForm(Model.Form, attributes: new() { ["data-form"] = "signup" });
		WriteHtml(f.Input(s => s.Nickname, attributes: new() { ["placeholder"] = "\"quoted\"", ["autocomplete"] = "nickname" }));
		WriteHtml(f.Input(s => s.Note, attributes: new() { ["maxlength"] = null }));
		WriteHtml(f.TextArea(s => s.Handle, attributes: new() { ["rows"] = "2" }));
		WriteHtml(f.Submit("Join", attributes: new() { ["class"] = "wide" }));
		WriteHtml(Model.Button("/signups/1/poke", "Poke", attributes: new() { ["hx-confirm"] = "Sure?", ["data-test"] = "poke" }));
		return Task.CompletedTask;
	}
}

/// <summary>Attributes of your own, and what <c>EnhanceWithHtmx()</c> puts on a form.</summary>
public class HtmxTests
{
	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	private static string Tag(string page, string containing) =>
		Regex.Matches(page, "<(form|input|textarea|button|select) [^>]*>").Select(m => m.Value).First(tag => tag.Contains(containing, StringComparison.Ordinal));

	private static async Task<string> Dressed()
	{
		await using var host = await Host.Start();
		host.Views.Add(host.Views.Find<Signup>()! with
		{
			FormPage = (model, _) => ValueTask.FromResult(new PageView(new DressedPage { Model = model }, model))
		});
		return await Page(host, "/signups/1/edit");
	}

	[Test]
	public async Task An_attribute_of_your_own_is_encoded()
	{
		var page = await Dressed();

		Tag(page, "name=\"Nickname\"").Should().Contain("placeholder=\"&quot;quoted&quot;\"");
		Tag(page, "class=\"form\"").Should().Contain("data-form=\"signup\"");
	}

	[Test]
	public async Task An_attribute_of_your_own_replaces_the_one_Plumb_writes_and_null_takes_it_away()
	{
		var page = await Dressed();

		var nickname = Tag(page, "name=\"Nickname\"");
		nickname.Should().Contain("autocomplete=\"nickname\"").And.NotContain("autocomplete=\"off\"");
		Tag(page, "name=\"Note\"").Should().NotContain("maxlength");
		Tag(page, "name=\"Handle\"").Should().Contain("rows=\"2\"").And.NotContain("rows=\"5\"");
		Tag(page, "class=\"wide\"").Should().NotContain("class=\"btn\"");
	}

	[Test]
	public async Task What_htmx_reads_goes_on_the_form_of_a_button()
	{
		var page = await Dressed();

		Tag(page, "action=\"/signups/1/poke\"").Should().Contain("hx-confirm=\"Sure?\"").And.NotContain("data-test");
		Tag(page, "data-test=\"poke\"").Should().StartWith("<button").And.NotContain("hx-confirm");
	}

	[Test]
	[Arguments("name")]
	[Arguments("ID")]
	[Arguments("value")]
	[Arguments("onclick=\"x\" data-y")]
	[Arguments("")]
	public async Task A_name_that_is_not_yours_or_not_a_name_is_refused(string name)
	{
		await Task.CompletedTask;

		var set = () => new Attributes { [name] = "x" };

		set.Should().Throw<ArgumentException>();
	}

	[Test]
	public async Task A_form_knows_nothing_of_htmx_unless_asked()
	{
		await using var host = await Host.Start();

		(await Page(host, "/orders/1/edit")).Should().NotContain(" hx-").And.NotContain("plumb-form");
	}

	[Test]
	public async Task A_button_that_adds_or_removes_a_row_replaces_only_the_form()
	{
		await using var host = await Host.Start(htmx: true);

		var page = await Page(host, "/orders/1/edit");

		page.Should().Contain("id=\"plumb-form-orders-1\"");
		Tag(page, "value=\"add:Lines\"")
			.Should()
			.Contain("hx-post=\"/orders/1\" hx-target=\"closest form\" hx-select=\"#plumb-form-orders-1\" hx-swap=\"outerHTML\"");
		Tag(page, "value=\"remove:Lines:0\"").Should().Contain("hx-post=\"/orders/1\"");
	}

	[Test]
	public async Task A_password_typed_before_a_row_button_is_kept_across_the_swap()
	{
		await using var plain = await Host.Start();
		await using var enhanced = await Host.Start(htmx: true);

		Tag(await Page(plain, "/accounts/new"), "type=\"password\"").Should().NotContain("hx-preserve");
		Tag(await Page(enhanced, "/accounts/new"), "type=\"password\"").Should().Contain("hx-preserve=\"true\"");
	}

	[Test]
	public async Task The_answer_to_such_a_button_holds_the_form_it_is_looked_for_in()
	{
		await using var host = await Host.Start(htmx: true);

		using var response = await host.Post("/orders/1", "/orders/1/edit", ("Lines.Index", ""), ("_row", "add:Lines"));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().Contain("id=\"plumb-form-orders-1\"").And.Contain("name=\"Lines[n0].Sku\"");
		host.Orders.Saves.Should().Be(0);
	}
}
