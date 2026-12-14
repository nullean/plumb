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

	private static async Task<string> Page(Host host, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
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
}
