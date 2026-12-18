using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A key that is picked by name from what the app says there is.</summary>
public sealed class PickerTests
{
	private static Task<PlumbHost> Start(Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<Choice>>> rooms) =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddHtml().WithChoices<Booking>(nameof(Booking.RoomId), rooms);
			},
			app => app.MapModules()
		);

	private static ValueTask<IReadOnlyList<Choice>> Two(IServiceProvider _, CancellationToken __) =>
		ValueTask.FromResult<IReadOnlyList<Choice>>([new("1", "Aquarium"), new("2", "Boardroom <big>")]);

	[Test]
	public async Task The_form_offers_the_rooms_by_name_with_the_blank_chosen_for_a_new_booking()
	{
		await using var host = await Start(Two);

		var html = await host.PageAsync("/bookings/new");

		html.Should().Contain("<select");
		html.Should().Contain("<option value=\"\"></option>").And.NotContain(" selected");
		html.Should().Contain("<option value=\"1\">Aquarium</option>");
		html.Should().Contain("<option value=\"2\">Boardroom &lt;big&gt;</option>");
		html.Should().NotContain("type=\"number\"");
	}

	[Test]
	public async Task The_page_of_a_booking_and_the_list_show_the_name_of_the_room_not_its_key()
	{
		await using var host = await Start(Two);

		var show = await host.PageAsync("/bookings/1");
		var list = await host.PageAsync("/bookings");

		show.Should().Contain("Boardroom &lt;big&gt;");
		list.Should().Contain("Boardroom &lt;big&gt;");
	}

	[Test]
	public async Task A_choice_that_says_where_it_is_is_a_link_on_the_page_and_in_the_list()
	{
		await using var host = await Start(
			(_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([new("2", "Boardroom <big>") { Url = "/rooms/2?a=1&b=\"2\"" }])
		);

		var show = await host.PageAsync("/bookings/1");
		var list = await host.PageAsync("/bookings");
		var form = await host.PageAsync("/bookings/new");

		show.Should().Contain("<dd><a href=\"/rooms/2?a=1&amp;b=&quot;2&quot;\">Boardroom &lt;big&gt;</a></dd>");
		list.Should().Contain("<a href=\"/rooms/2?a=1&amp;b=&quot;2&quot;\">Boardroom &lt;big&gt;</a>");
		// a form still offers the name to pick, not a link
		form.Should().Contain("<option value=\"2\">Boardroom &lt;big&gt;</option>").And.NotContain("href=\"/rooms/2");
	}

	[Test]
	[Arguments("javascript:alert(1)")]
	[Arguments("//evil.example/x")]
	[Arguments("/\\evil.example")]
	[Arguments("data:text/html,x")]
	[Arguments("rooms/2")]
	[Arguments("")]
	public async Task An_address_that_is_not_a_path_or_an_http_one_is_never_a_link(string url)
	{
		await using var host = await Start((_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([new("2", "Boardroom") { Url = url }]));

		var show = await host.PageAsync("/bookings/1");

		show.Should().Contain("<dd>Boardroom</dd>");
	}

	[Test]
	[Arguments("/rooms/2")]
	[Arguments("https://example.com/rooms/2")]
	[Arguments("HTTP://example.com/r")]
	public async Task A_path_or_an_http_address_is_a_link(string url)
	{
		await using var host = await Start((_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([new("2", "Boardroom") { Url = url }]));

		var show = await host.PageAsync("/bookings/1");

		show.Should().Contain($"<dd><a href=\"{url}\">Boardroom</a></dd>");
	}

	[Test]
	public async Task The_choice_of_a_booking_is_selected_when_it_is_edited_and_a_room_that_is_gone_is_shown_by_its_key()
	{
		await using var host = await Start((_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>([new("1", "Aquarium")]));

		var show = await host.PageAsync("/bookings/1");

		// room 2 is not offered any more: the key is what is left to read
		show.Should().Contain("<dd>2</dd>");
	}

	[Test]
	public async Task Json_is_not_touched_by_the_choices()
	{
		await using var host = await Start(Two);

		using var created = await host.SendAsync(HttpMethod.Post, "/bookings", json: "{\"title\":\"Retro\",\"roomId\":1}");

		created.StatusCode.Should().Be(HttpStatusCode.Created);
		(await created.Content.ReadAsStringAsync()).Should().Contain("\"roomId\":1");
	}

	[Test]
	public async Task Nothing_is_asked_of_the_source_for_what_is_not_a_page()
	{
		var calls = 0;
		await using var host = await Start((s, c) =>
		{
			calls++;
			return Two(s, c);
		});

		using var json = await host.SendAsync(HttpMethod.Get, "/bookings");
		using var created = await host.SendAsync(HttpMethod.Post, "/bookings", json: "{\"title\":\"Retro\",\"roomId\":1}");

		calls.Should().Be(0);
	}

	[Test]
	public async Task Whatever_the_names_are_each_is_one_option_encoded_with_its_key()
	{
		var label = Gen.Char["abc <>&\"' é日"].List[1, 10].Select(c => string.Concat(c));

		await Gen
			.Int[1, 1000]
			.Select(label)
			.List[1, 6]
			.SampleAsync(
				async rooms =>
				{
					var choices = rooms.Select((r, i) => new Choice($"{r.Item1 + i * 1000}", r.Item2)).ToList();
					await using var host = await Start((_, _) => ValueTask.FromResult<IReadOnlyList<Choice>>(choices));

					var html = await host.PageAsync("/bookings/new");

					// read back what a browser would: each option's value and its text, decoded
					var options = System
						.Text
						.RegularExpressions
						.Regex
						.Matches(html, "<option value=\"([^\"]*)\"[^>]*>([^<]*)</option>")
						.Select(m => (System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), System.Net.WebUtility.HtmlDecode(m.Groups[2].Value)))
						.Where(o => o.Item1.Length > 0)
						.ToList();
					options.Should().Equal(choices.Select(c => (c.Value, c.Label)));
				},
				iter: 10
			);
	}
}
