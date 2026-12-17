using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A value as an input is given it, and what posting it back reads.</summary>
public class FormValueTests
{
	private static FormReader Posting(string value) => new(new FormCollection(new Dictionary<string, StringValues> { ["At"] = value }));

	private static readonly DateTimeOffset Stored = new(2026, 12, 14, 10, 30, 0, TimeSpan.FromHours(2));

	[Test]
	public async Task A_date_with_an_offset_keeps_it_when_shown()
	{
		await Task.CompletedTask;

		FormReader.Format(Stored).Should().Be("2026-12-14T10:30:00+02:00");
	}

	[Test]
	public async Task A_date_with_an_offset_keeps_it_when_the_clock_time_comes_back()
	{
		await Task.CompletedTask;

		Posting("2026-12-14T10:30:00").Value("At", Stored).Should().BeExactly(Stored);
		Posting("2026-12-14T11:45").Value("At", Stored).Should().BeExactly(new DateTimeOffset(2026, 12, 14, 11, 45, 0, TimeSpan.FromHours(2)));
		Posting("2026-12-14T11:45")
			.Optional<DateTimeOffset>("At", Stored)
			.Should()
			.BeExactly(new DateTimeOffset(2026, 12, 14, 11, 45, 0, TimeSpan.FromHours(2)));
	}

	[Test]
	public async Task A_new_date_with_an_offset_is_UTC_unless_it_says_otherwise()
	{
		await Task.CompletedTask;

		Posting("2026-12-14T11:45").Optional<DateTimeOffset>("At", null).Should().BeExactly(new DateTimeOffset(2026, 12, 14, 11, 45, 0, TimeSpan.Zero));
		Posting("2026-12-14T11:45:00-05:00").Value("At", Stored).Should().BeExactly(new DateTimeOffset(2026, 12, 14, 11, 45, 0, TimeSpan.FromHours(-5)));
	}

	[Test]
	public async Task A_form_shows_the_clock_time_and_saving_it_changes_nothing()
	{
		await using var host = await Host.Start();

		var form = await Page(host, "/meetings/1/edit");
		form.Should().Contain("value=\"2026-12-14T10:30:00\"");
		(await Page(host, "/meetings/1")).Should().Contain("2026-12-14T10:30:00&#x2B;02:00");

		using var response = await host.Post("/meetings/1", "/meetings/1/edit", ("At", "2026-12-14T10:30:00"), ("Ends", ""));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Meetings.Stored.At.Should().BeExactly(Stored);
		host.Meetings.Stored.Ends.Should().BeNull();
	}

	private static async Task<string> Page(Host host, string path, string? zone = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		if (zone is not null)
			request.Headers.Add("X-Zone", zone);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task A_date_that_cannot_hold_the_offset_is_an_invalid_value()
	{
		await Task.CompletedTask;
		var reader = Posting("0001-01-01T00:00");

		reader.Value("At", Stored).Should().BeExactly(Stored);

		reader.Result(0).Errors.Should().ContainSingle().Which.Member.Should().Be("At");
	}

	private const string Amsterdam = "Europe/Amsterdam";

	[Test]
	public async Task A_date_typed_by_a_user_in_a_time_zone_is_read_in_it_whatever_the_offset_the_value_had()
	{
		await using var host = await Host.Start();
		var winter = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(1));
		var summer = new DateTimeOffset(2026, 6, 14, 9, 0, 0, TimeSpan.FromHours(2));

		using var first = await host.Post(
			"/meetings/1",
			"/meetings/1/edit",
			new Dictionary<string, string> { ["X-Zone"] = Amsterdam },
			("At", "2026-12-14T09:00"),
			("Ends", "2026-06-14T09:00")
		);

		first.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Meetings.Stored.At.Should().BeExactly(winter);
		host.Meetings.Stored.Ends.Should().BeExactly(summer);
	}

	[Test]
	public async Task A_form_shows_a_date_in_the_time_zone_of_the_user()
	{
		await using var host = await Host.Start();

		var amsterdam = await Page(host, "/meetings/1/edit", Amsterdam);
		var tokyo = await Page(host, "/meetings/1/edit", "Asia/Tokyo");
		var shown = await Page(host, "/meetings/1", Amsterdam);

		// 10:30+02:00 is 09:30 UTC, 10:30 in Amsterdam in winter being +01:00 and 18:30 in Tokyo
		amsterdam.Should().Contain("value=\"2026-12-14T09:30:00\"");
		tokyo.Should().Contain("value=\"2026-12-14T17:30:00\"");
		shown.Should().Contain("2026-12-14T09:30:00&#x2B;01:00");
	}

	[Test]
	public async Task A_time_the_zone_skips_is_not_a_valid_value_and_a_request_without_a_zone_is_as_before()
	{
		await using var host = await Host.Start();

		using var skipped = await host.Post(
			"/meetings/1",
			"/meetings/1/edit",
			new Dictionary<string, string> { ["X-Zone"] = Amsterdam },
			("At", "2026-03-29T02:30"),
			("Ends", "")
		);
		using var none = await host.Post("/meetings/1", "/meetings/1/edit", ("At", "2026-12-14T11:45"), ("Ends", ""));

		skipped.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		none.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Meetings.Stored.At.Should().BeExactly(new DateTimeOffset(2026, 12, 14, 11, 45, 0, TimeSpan.FromHours(2)));
	}
}
