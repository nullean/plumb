namespace Nullean.Plumb;

/// <summary>
/// When a schedule fires: a five-field cron expression (minute, hour, day of month, month, day of week) that is parsed once and never looked up by
/// name. Make one with a factory (<see cref="Daily"/>, <see cref="Weekly"/>, <see cref="EveryMinutes"/>...) or <see cref="Parse(string)"/>.
/// Fields take <c>*</c>, numbers, lists (<c>1,15</c>), ranges (<c>1-5</c>), steps (<c>*/5</c>, <c>10-30/10</c>) and the names <c>JAN-DEC</c> and
/// <c>SUN-SAT</c>; <c>7</c> is a Sunday too. <c>?</c>, <c>L</c>, <c>W</c> and <c>#</c> are not accepted. When both day of month and day of week are
/// given, a day matches either, as in classic cron.
/// </summary>
public readonly record struct CronExpression
{
	private const int GiveUpAfterYears = 9; // 0 0 29 2 * can wait eight years across a skipped leap year

	private readonly string? _text;
	private readonly ulong _minutes;
	private readonly uint _hours;
	private readonly uint _days; // bit n is day n of the month, 1 to 31
	private readonly ushort _months; // bit n is month n, 1 to 12
	private readonly byte _weekdays; // bit n is day n of the week, 0 is Sunday
	private readonly bool _daysAreStar;
	private readonly bool _weekdaysAreStar;

	private CronExpression(CronFields fields)
	{
		_text = fields.Text;
		_minutes = fields.Minutes;
		_hours = fields.Hours;
		_days = fields.Days;
		_months = fields.Months;
		_weekdays = fields.Weekdays;
		_daysAreStar = fields.DaysAreStar;
		_weekdaysAreStar = fields.WeekdaysAreStar;
	}

	/// <summary>Every <paramref name="minutes"/> minutes, on the hour's multiples of it: <c>*/5 * * * *</c>.</summary>
	public static CronExpression EveryMinutes(int minutes) => Parse($"*/{Within(minutes, 1, 59, nameof(minutes))} * * * *");

	/// <summary>Once an hour, at <paramref name="minute"/> past.</summary>
	public static CronExpression Hourly(int minute = 0) => Parse($"{Within(minute, 0, 59, nameof(minute))} * * * *");

	/// <summary>Once a day, at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
	public static CronExpression Daily(int hour, int minute = 0) => Parse($"{Within(minute, 0, 59, nameof(minute))} {Within(hour, 0, 23, nameof(hour))} * * *");

	/// <summary>Monday to Friday, at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
	public static CronExpression Weekdays(int hour, int minute = 0) =>
		Parse($"{Within(minute, 0, 59, nameof(minute))} {Within(hour, 0, 23, nameof(hour))} * * 1-5");

	/// <summary>Once a week, on <paramref name="day"/> at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
	public static CronExpression Weekly(DayOfWeek day, int hour, int minute = 0) =>
		Parse($"{Within(minute, 0, 59, nameof(minute))} {Within(hour, 0, 23, nameof(hour))} * * {(int)day}");

	/// <summary>Once a month, on <paramref name="day"/> (a month without it is skipped) at <paramref name="hour"/>:<paramref name="minute"/>.</summary>
	public static CronExpression Monthly(int day, int hour, int minute = 0) =>
		Parse($"{Within(minute, 0, 59, nameof(minute))} {Within(hour, 0, 23, nameof(hour))} {Within(day, 1, 31, nameof(day))} * *");

	private static int Within(int value, int min, int max, string name) =>
		value >= min && value <= max ? value : throw new ArgumentOutOfRangeException(name, value, $"{name} is {min} to {max}.");

	/// <summary>Reads an expression; a <see cref="FormatException"/> names the field that is wrong.</summary>
	public static CronExpression Parse(string text)
	{
		ArgumentNullException.ThrowIfNull(text);
		return TryParse(text, out var value, out var error) ? value : throw new FormatException(error);
	}

	/// <summary>Reads an expression, or says false.</summary>
	public static bool TryParse(string? text, out CronExpression value) => TryParse(text, out value, out _);

	/// <summary>Reads an expression, or says false and what is wrong with it, naming the field.</summary>
	public static bool TryParse(string? text, out CronExpression value, out string? error)
	{
		if (!CronSyntax.TryRead(text, out var fields, out error))
		{
			value = default;
			return false;
		}
		value = new CronExpression(fields);
		return true;
	}

	/// <summary>The five fields as written, single-spaced: what an inspector shows, and what an engine behind a facade is given.</summary>
	public override string ToString() => _text ?? "";

	/// <summary>
	/// The first time after <paramref name="after"/> this fires, in <paramref name="zone"/>'s wall-clock time, or null when it never does (<c>0 0 31 2 *</c>).
	/// A time that does not exist (the hour skipped when the clocks go forward) fires when the gap ends. A time that happens twice (the clocks going back)
	/// fires at its first occurrence only; an expression that fires every hour (<c>*/15 * * * *</c>) keeps firing through the repeated hour.
	/// </summary>
	public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
	{
		ArgumentNullException.ThrowIfNull(zone);
		if (_text is null)
			throw new InvalidOperationException("This CronExpression has no value: make one with Parse or a factory.");

		var local = Floor(TimeZoneInfo.ConvertTime(after, zone).DateTime);
		var first = Scan(local.AddMinutes(1), after, zone, secondPass: false, stop: null);
		if (_hours != AllHours || first is null)
			return first?.Instant;
		// every hour matches, so the hour the clocks repeat fires through its second pass as well
		var second = Scan(local.AddMinutes(1).AddHours(-1), after, zone, secondPass: true, stop: first.Value.Local.AddHours(1));
		return second is { } s && s.Instant < first.Value.Instant ? s.Instant : first.Value.Instant;
	}

	/// <summary>Every time this fires after <paramref name="from"/>, in order, until it never does.</summary>
	public IEnumerable<DateTimeOffset> Occurrences(DateTimeOffset from, TimeZoneInfo zone)
	{
		for (var next = Next(from, zone); next is { } at; next = Next(at, zone))
			yield return at;
	}

	private const uint AllHours = (1U << 24) - 1;

	private static DateTime Floor(DateTime time) => new(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0, DateTimeKind.Unspecified);

	// walks the wall-clock times that match, from `start`, to the first whose instant is after `after`
	private (DateTimeOffset Instant, DateTime Local)? Scan(DateTime start, DateTimeOffset after, TimeZoneInfo zone, bool secondPass, DateTime? stop)
	{
		var give = start.AddYears(GiveUpAfterYears);
		var from = start;
		while (Match(from, give) is { } local)
		{
			from = local.AddMinutes(1);
			if (stop is { } limit && local > limit)
				return null;
			if (zone.IsInvalidTime(local))
			{
				// the time is not on the clock: it fires where the gap ends, in the first pass only (the second pass is for repeated hours)
				if (secondPass)
					continue;
				var end = local;
				while (zone.IsInvalidTime(end))
					end = end.AddMinutes(1);
				return (new DateTimeOffset(end, zone.GetUtcOffset(end)), local);
			}
			else if (zone.IsAmbiguousTime(local))
			{
				var offsets = zone.GetAmbiguousTimeOffsets(local);
				var (early, late) = offsets[0] > offsets[1] ? (offsets[0], offsets[1]) : (offsets[1], offsets[0]);
				var instant = new DateTimeOffset(local, secondPass ? late : early);
				if (instant > after)
					return (instant, local);
			}
			else if (!secondPass)
			{
				var instant = new DateTimeOffset(local, zone.GetUtcOffset(local));
				if (instant > after)
					return (instant, local);
			}
		}
		return null;
	}

	// the first wall-clock minute at or after `from` that this matches, or null past `give`
	private DateTime? Match(DateTime from, DateTime give)
	{
		var t = from;
		while (t < give)
		{
			if ((_months & (1 << t.Month)) == 0)
			{
				t = new DateTime(t.Year, t.Month, 1).AddMonths(1);
				continue;
			}
			if (!DayMatches(t))
			{
				t = t.Date.AddDays(1);
				continue;
			}
			if ((_hours & (1U << t.Hour)) == 0)
			{
				t = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0).AddHours(1);
				continue;
			}
			if ((_minutes & (1UL << t.Minute)) == 0)
			{
				t = t.AddMinutes(1);
				continue;
			}
			return new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, DateTimeKind.Unspecified);
		}
		return null;
	}

	private bool DayMatches(DateTime t)
	{
		var ofMonth = (_days & (1U << t.Day)) != 0;
		var ofWeek = (_weekdays & (1 << (int)t.DayOfWeek)) != 0;
		return !_daysAreStar && !_weekdaysAreStar ? ofMonth || ofWeek : ofMonth && ofWeek;
	}
}
