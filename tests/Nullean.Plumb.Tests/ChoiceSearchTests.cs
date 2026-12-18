using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A key whose choices are too many to list: a search box over a select, served by the app's own search.</summary>
public sealed class ChoiceSearchTests
{
	private static readonly Choice[] Rooms = [.. Enumerable.Range(1, 5000).Select(i => new Choice($"{i}", i == 2 ? "Boardroom <big>" : $"Room {i}"))];

	private static Task<PlumbHost> Start(bool htmx = true, Action<IEndpointConventionBuilder>? convention = null, List<string>? seen = null) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			var modules = builder.Services.AddModules().AddJson().AddHtml();
			if (htmx)
				_ = modules.EnhanceWithHtmx();
			_ = modules.WithChoiceSearch<Booking>(nameof(Booking.RoomId), (_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([
				.. Rooms.Take(3).Where(c => c.Value != "2")
			]), (_, key, _) => ValueTask.FromResult(Rooms.FirstOrDefault(c => c.Value == key)), (_, q, _) =>
			{
				seen?.Add(q);
				return ValueTask.FromResult<IReadOnlyList<Choice>>([.. Rooms.Where(c => c.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(500)]);
			});
		}, app =>
		{
			app.MapModules();
			var search = app.MapChoiceSearch();
			convention?.Invoke(search);
		});

	[Test]
	public async Task The_form_lists_the_first_choices_and_the_one_the_record_has_and_not_the_five_thousand()
	{
		await using var host = await Start();

		var html = await host.PageAsync("/bookings/1/edit");

		html.Should().Contain("<option value=\"1\">Room 1</option>");
		html.Should().Contain("<option value=\"2\" selected>Boardroom &lt;big&gt;</option>");
		html.Should().NotContain("Room 4000");
		html
			.Should()
			.Contain("type=\"search\"")
			.And
			.Contain("hx-get=\"/_choices/Booking/RoomId\"")
			.And
			.Contain("hx-trigger=\"input changed delay:250ms, search\"");
		// the box posts nothing: it belongs to a form that is not there
		html.Should().MatchRegex("<input[^>]*type=\"search\"[^>]*form=\"[^\"]*-search\"[^>]*enterkeyhint=\"search\"");
		html.Should().Contain("&quot;keep&quot;:&quot;2&quot;");
	}

	[Test]
	public async Task Without_script_the_form_is_the_select_alone()
	{
		await using var host = await Start(htmx: false);

		var html = await host.PageAsync("/bookings/1/edit");

		html.Should().NotContain("type=\"search\"").And.NotContain("hx-get");
		html.Should().Contain("<select").And.Contain("<option value=\"2\" selected>Boardroom &lt;big&gt;</option>");
	}

	[Test]
	public async Task The_page_and_the_list_show_the_name_of_a_room_the_first_choices_do_not_have()
	{
		await using var host = await Start();

		(await host.PageAsync("/bookings/1")).Should().Contain("Boardroom &lt;big&gt;");
		(await host.PageAsync("/bookings")).Should().Contain("Boardroom &lt;big&gt;");
	}

	[Test]
	public async Task A_search_answers_with_options_the_record_s_own_choice_first_and_selected()
	{
		await using var host = await Start();

		using var response = await host.SendAsync(HttpMethod.Get, "/_choices/Booking/RoomId?q=room%204000&keep=2", accept: "*/*");
		var body = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		body.Should().StartWith(
			"<option value=\"\"></option><option value=\"2\" selected>Boardroom &lt;big&gt;</option><option value=\"4000\">Room 4000</option>"
		);
		response.Headers.CacheControl!.NoStore.Should().BeTrue();
	}

	[Test]
	public async Task A_search_for_nothing_or_for_too_much_asks_the_app_nothing_and_never_says_more_than_fifty()
	{
		var seen = new List<string>();
		await using var host = await Start(seen: seen);

		var empty = await (await host.SendAsync(HttpMethod.Get, "/_choices/Booking/RoomId", accept: "*/*")).Content.ReadAsStringAsync();
		var long_ = await (await host.SendAsync(
			HttpMethod.Get,
			$"/_choices/Booking/RoomId?q={new string('a', 101)}",
			accept: "*/*"
		)).Content.ReadAsStringAsync();
		var many = await (await host.SendAsync(HttpMethod.Get, "/_choices/Booking/RoomId?q=room", accept: "*/*")).Content.ReadAsStringAsync();

		empty.Should().Be("<option value=\"\"></option>");
		long_.Should().Be("<option value=\"\"></option>");
		seen.Should().Equal("room");
		many.Split("<option").Length.Should().Be(1 + 1 + 50);
	}

	[Test]
	public async Task A_property_that_has_no_search_is_a_404_and_the_search_can_be_kept_to_signed_in_users()
	{
		await using var open = await Start();
		await using var closed = await Start(convention: c => c.RequireAuthorization());

		using var unknown = await open.SendAsync(HttpMethod.Get, "/_choices/Booking/Title?q=x", accept: "*/*");
		using var nobody = await open.SendAsync(HttpMethod.Get, "/_choices/Nothing/RoomId?q=x", accept: "*/*");
		using var anonymous = await closed.SendAsync(HttpMethod.Get, "/_choices/Booking/RoomId?q=x", accept: "*/*");

		unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
		nobody.StatusCode.Should().Be(HttpStatusCode.NotFound);
		anonymous.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Redirect);
	}

	[Test]
	public async Task A_property_with_a_plain_list_of_choices_is_not_searchable()
	{
		await using var host = await PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder
				.Services
				.AddModules()
				.AddJson()
				.AddHtml()
				.WithChoices<Booking>(nameof(Booking.RoomId), (_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([new("2", "Boardroom")]));
		}, app =>
		{
			_ = app.MapModules();
			_ = app.MapChoiceSearch();
		});

		using var response = await host.SendAsync(HttpMethod.Get, "/_choices/Booking/RoomId?q=b", accept: "*/*");
		var form = await host.PageAsync("/bookings/new");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		form.Should().NotContain("type=\"search\"");
	}

	[Test]
	public async Task Whatever_is_typed_the_options_are_markup_that_cannot_break_out_and_hold_what_was_found()
	{
		await using var host = await Start();

		await Gen.String["<>\"'&abc 0"].SampleAsync(
			async q =>
			{
				using var response = await host.SendAsync(
					HttpMethod.Get,
					$"/_choices/Booking/RoomId?q={Uri.EscapeDataString(q)}&keep={Uri.EscapeDataString(q)}",
					accept: "*/*"
				);
				var body = await response.Content.ReadAsStringAsync();

				response.StatusCode.Should().Be(HttpStatusCode.OK);
				body.Should().StartWith("<option value=\"\"></option>");
				body
					.Replace("<option value=\"\"></option>", "")
					.Replace("</option>", "")
					.Split("<option")
					.Skip(1)
					.Should()
					.OnlyContain(o => o.StartsWith(" value=\"") || o.StartsWith("value=\""));
				body.Should().NotContain("<big>");
			},
			iter: 60
		);
	}
}
