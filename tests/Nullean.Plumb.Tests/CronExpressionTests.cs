using System.Globalization;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class CronExpressionTests
{
	private static readonly TimeZoneInfo Amsterdam = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
	private static readonly TimeZoneInfo Kolkata = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

	private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

	private static DateTimeOffset? Next(string cron, string after, TimeZoneInfo? zone = null) =>
		CronExpression.Parse(cron).Next(Utc(after), zone ?? TimeZoneInfo.Utc);

	[Test]
	public void The_factories_are_the_cron_text_they_say()
	{
		CronExpression.EveryMinutes(5).ToString().Should().Be("*/5 * * * *");
		CronExpression.Hourly(15).ToString().Should().Be("15 * * * *");
		CronExpression.Daily(3).ToString().Should().Be("0 3 * * *");
		CronExpression.Daily(3, 30).ToString().Should().Be("30 3 * * *");
		CronExpression.Weekdays(8).ToString().Should().Be("0 8 * * 1-5");
		CronExpression.Weekly(DayOfWeek.Monday, 8).ToString().Should().Be("0 8 * * 1");
		CronExpression.Weekly(DayOfWeek.Sunday, 8).ToString().Should().Be("0 8 * * 0");
		CronExpression.Monthly(1, 6).ToString().Should().Be("0 6 1 * *");
	}

	[Test]
	public void A_factory_refuses_a_value_outside_its_field()
	{
		var tooOften = () => CronExpression.EveryMinutes(0);
		var tooSeldom = () => CronExpression.EveryMinutes(60);
		var hour = () => CronExpression.Daily(24);
		var minute = () => CronExpression.Hourly(-1);
		var day = () => CronExpression.Monthly(0, 3);
		var lastDay = () => CronExpression.Monthly(32, 3);

		tooOften.Should().Throw<ArgumentOutOfRangeException>();
		tooSeldom.Should().Throw<ArgumentOutOfRangeException>();
		hour.Should().Throw<ArgumentOutOfRangeException>();
		minute.Should().Throw<ArgumentOutOfRangeException>();
		day.Should().Throw<ArgumentOutOfRangeException>();
		lastDay.Should().Throw<ArgumentOutOfRangeException>();
		CronExpression.Daily(0).ToString().Should().Be("0 0 * * *");
	}

	[Test]
	public void Text_is_kept_single_spaced_and_two_spellings_of_it_are_equal()
	{
		CronExpression.Parse("  0   3 *\t* *  ").ToString().Should().Be("0 3 * * *");
		CronExpression.Parse("0 3 * * *").Should().Be(CronExpression.Daily(3));
	}

	[Test]
	[Arguments("", "needs 5 fields")]
	[Arguments("* * * *", "found 4")]
	[Arguments("* * * * * *", "found 6")]
	[Arguments("60 * * * *", "field 'minute': 60 is outside 0-59")]
	[Arguments("* 24 * * *", "field 'hour': 24 is outside 0-23")]
	[Arguments("* * 0 * *", "field 'day-of-month': 0 is outside 1-31")]
	[Arguments("* * * 13 *", "field 'month': 13 is outside 1-12")]
	[Arguments("* * * * 8", "field 'day-of-week': 8 is outside 0-7")]
	[Arguments("*/0 * * * *", "field 'minute': the step")]
	[Arguments("5-1 * * * *", "field 'minute': the range '5-1' runs backwards")]
	[Arguments("1,,2 * * * *", "field 'minute' has an empty value")]
	[Arguments("? * * * *", "field 'minute': '?' is not supported")]
	[Arguments("* * L * *", "field 'day-of-month': 'L' is not supported")]
	[Arguments("* * * * 5#2", "field 'day-of-week': '5#2' is not supported")]
	[Arguments("* * * FOO *", "field 'month': 'FOO' is not a number or a name")]
	[Arguments("MON * * * *", "field 'minute': 'MON' is not a number")]
	public void A_bad_expression_says_which_field_and_why(string text, string expected)
	{
		CronExpression.TryParse(text, out _, out var error).Should().BeFalse();
		error.Should().Contain(expected);

		var parse = () => CronExpression.Parse(text);
		parse.Should().Throw<FormatException>().WithMessage($"*{expected}*");
	}

	[Test]
	public void Nothing_is_not_an_expression()
	{
		CronExpression.TryParse(null, out _).Should().BeFalse();
		var parse = () => CronExpression.Parse(null!);
		parse.Should().Throw<ArgumentNullException>();
	}

	[Test]
	[Arguments("*/15 * * * *", "2026-01-01T10:07:30Z", "2026-01-01T10:15:00Z")]
	[Arguments("*/15 * * * *", "2026-01-01T10:15:00Z", "2026-01-01T10:30:00Z")] // strictly after
	[Arguments("*/15 * * * *", "2026-01-01T10:45:00Z", "2026-01-01T11:00:00Z")]
	[Arguments("0 3 * * *", "2026-12-17T03:00:00Z", "2026-12-18T03:00:00Z")]
	[Arguments("0 3 * * *", "2026-12-17T02:59:59Z", "2026-12-17T03:00:00Z")]
	[Arguments("10-30/10 * * * *", "2026-01-01T10:30:00Z", "2026-01-01T11:10:00Z")]
	[Arguments("5/20 * * * *", "2026-01-01T10:25:00Z", "2026-01-01T10:45:00Z")] // 5, 25, 45: a step from a start runs to the end of the field
	[Arguments("5,50 * * * *", "2026-01-01T10:05:00Z", "2026-01-01T10:50:00Z")]
	[Arguments("0 8 * * 1", "2026-12-17T12:00:00Z", "2026-12-21T08:00:00Z")] // a Monday
	[Arguments("0 0 * * 7", "2026-12-17T12:00:00Z", "2026-12-20T00:00:00Z")] // 7 is a Sunday
	[Arguments("0 0 * * 0", "2026-12-17T12:00:00Z", "2026-12-20T00:00:00Z")]
	[Arguments("0 9 * JAN-MAR MON-FRI", "2026-12-17T12:00:00Z", "2027-01-01T09:00:00Z")] // names, and a Friday
	[Arguments("0 6 31 * *", "2026-04-15T00:00:00Z", "2026-05-31T06:00:00Z")] // April has no 31st
	[Arguments("0 0 29 2 *", "2026-03-01T00:00:00Z", "2028-02-29T00:00:00Z")] // the next leap day
	[Arguments("0 0 13 * 5", "2026-12-17T12:00:00Z", "2026-12-18T00:00:00Z")] // both given: the 13th or a Friday, here the Friday
	[Arguments("59 23 31 12 *", "2026-12-31T23:59:00Z", "2027-12-31T23:59:00Z")] // a year end
	public void It_finds_the_next_time_after(string cron, string after, string expected) => Next(cron, after).Should().Be(Utc(expected));

	[Test]
	public void A_date_that_does_not_exist_never_comes()
	{
		Next("0 0 31 2 *", "2026-01-01T00:00:00Z").Should().BeNull();
		Next("0 0 30 2 *", "2026-01-01T00:00:00Z").Should().BeNull();
	}

	[Test]
	public void The_time_is_the_zones_wall_clock()
	{
		// 05:30 in Kolkata, so 08:00 there is the same day at 02:30 UTC
		Next("0 8 * * *", "2026-12-17T00:00:00Z", Kolkata).Should().Be(Utc("2026-12-17T02:30:00Z"));
		// ...and past 08:00 there, tomorrow
		Next("0 8 * * *", "2026-12-17T03:00:00Z", Kolkata).Should().Be(Utc("2026-12-18T02:30:00Z"));
		// Amsterdam in winter is an hour ahead
		Next("0 8 * * *", "2026-12-17T00:00:00Z", Amsterdam).Should().Be(Utc("2026-12-17T07:00:00Z"));
	}

	[Test]
	public void A_time_the_clocks_skip_fires_when_the_gap_ends()
	{
		// 2026-03-29: 02:00 CET becomes 03:00 CEST, so 02:30 does not exist; 03:00 CEST is 01:00 UTC
		var skipped = Next("30 2 * * *", "2026-03-28T12:00:00Z", Amsterdam);
		skipped.Should().Be(Utc("2026-03-29T01:00:00Z"));

		// and it is back to 02:30 the day after, 00:30 UTC
		Next("30 2 * * *", "2026-03-29T01:00:00Z", Amsterdam).Should().Be(Utc("2026-03-30T00:30:00Z"));
	}

	[Test]
	public void A_time_the_clocks_repeat_fires_once()
	{
		// 2026-10-25: 03:00 CEST becomes 02:00 CET, so 02:30 happens at 00:30 UTC and again at 01:30 UTC
		Next("30 2 * * *", "2026-10-24T12:00:00Z", Amsterdam).Should().Be(Utc("2026-10-25T00:30:00Z"));
		Next("30 2 * * *", "2026-10-25T00:30:00Z", Amsterdam).Should().Be(Utc("2026-10-26T01:30:00Z"));
		// from inside the repeat, the next is tomorrow's
		Next("30 2 * * *", "2026-10-25T01:00:00Z", Amsterdam).Should().Be(Utc("2026-10-26T01:30:00Z"));
	}

	[Test]
	public void An_every_half_hour_schedule_keeps_firing_through_the_repeated_hour()
	{
		var fires = CronExpression.Parse("*/30 * * * *").Occurrences(Utc("2026-10-25T00:20:00Z"), Amsterdam).Take(5).ToArray();

		fires.Should().Equal(
			Utc("2026-10-25T00:30:00Z"), // 02:30 CEST
			Utc("2026-10-25T01:00:00Z"), // 02:00 CET
			Utc("2026-10-25T01:30:00Z"), // 02:30 CET
			Utc("2026-10-25T02:00:00Z"), // 03:00 CET
			Utc("2026-10-25T02:30:00Z")
		);
	}

	[Test]
	public void An_every_half_hour_schedule_fires_once_at_the_gap_ends_and_not_for_each_skipped_slot()
	{
		var fires = CronExpression
			.Parse("*/30 * * * *")
			.Occurrences(Utc("2026-03-29T00:10:00Z"), Amsterdam) // 01:10 CET
			.Take(3)
			.ToArray();

		fires.Should().Equal(
			Utc("2026-03-29T00:30:00Z"), // 01:30 CET
			Utc("2026-03-29T01:00:00Z"), // 03:00 CEST, the 02:00 and 02:30 that do not exist fire here once
			Utc("2026-03-29T01:30:00Z") // 03:30 CEST
		);
	}

	[Test]
	public void Occurrences_go_on_in_order()
	{
		var fires = CronExpression.EveryMinutes(1).Occurrences(Utc("2026-01-01T00:00:30Z"), TimeZoneInfo.Utc).Take(3).ToArray();

		fires.Should().Equal(Utc("2026-01-01T00:01:00Z"), Utc("2026-01-01T00:02:00Z"), Utc("2026-01-01T00:03:00Z"));
	}

	[Test]
	public void A_default_expression_has_no_text_and_cannot_say_when()
	{
		default(CronExpression).ToString().Should().BeEmpty();
		var next = () => default(CronExpression).Next(DateTimeOffset.UtcNow, TimeZoneInfo.Utc);
		next.Should().Throw<InvalidOperationException>();
	}
}
