using System.Globalization;

namespace Nullean.Plumb;

/// <summary>The five fields of a cron expression as sets of what they match.</summary>
internal readonly struct CronFields(string text, ulong minutes, uint hours, uint days, ushort months, byte weekdays, bool daysAreStar, bool weekdaysAreStar)
{
	/// <summary>The fields as written, single-spaced.</summary>
	public string Text { get; } = text;

	/// <summary>Bit n is minute n, 0 to 59.</summary>
	public ulong Minutes { get; } = minutes;

	/// <summary>Bit n is hour n, 0 to 23.</summary>
	public uint Hours { get; } = hours;

	/// <summary>Bit n is day n of the month, 1 to 31.</summary>
	public uint Days { get; } = days;

	/// <summary>Bit n is month n, 1 to 12.</summary>
	public ushort Months { get; } = months;

	/// <summary>Bit n is day n of the week, 0 (Sunday) to 6.</summary>
	public byte Weekdays { get; } = weekdays;

	/// <summary>The day-of-month field starts with <c>*</c>, so it does not restrict the day by itself.</summary>
	public bool DaysAreStar { get; } = daysAreStar;

	/// <summary>The day-of-week field starts with <c>*</c>.</summary>
	public bool WeekdaysAreStar { get; } = weekdaysAreStar;
}

// Compiled into the source generator as well, which checks a cron string in the code: it uses only what netstandard2.0 has
internal static class CronSyntax
{
	private static readonly string[] MonthNames = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
	private static readonly string[] DayNames = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];

	/// <summary>Reads the text, or says false and what is wrong with it, naming the field.</summary>
	public static bool TryRead(string? text, out CronFields fields, out string? error)
	{
		fields = default;
		if (text is null)
		{
			error = "A cron expression is needed.";
			return false;
		}
		var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length != 5)
		{
			error = $"Cron expression '{text}' needs 5 fields (minute hour day-of-month month day-of-week), found {parts.Length}.";
			return false;
		}
		if (
			!Field(parts[0], 0, 59, null, "minute", out var minutes, out error) || !Field(parts[1], 0, 23, null, "hour", out var hours, out error) ||
			!Field(parts[2], 1, 31, null, "day-of-month", out var days, out error) || !Field(parts[3], 1, 12, MonthNames, "month", out var months, out error) ||
			!Field(parts[4], 0, 7, DayNames, "day-of-week", out var weekdays, out error)
		)
		{
			error = $"Cron expression '{text}': {error}";
			return false;
		}
		// 7 is a Sunday as well
		if ((weekdays & (1UL << 7)) != 0)
			weekdays = (weekdays & ~(1UL << 7)) | 1UL;
		fields = new CronFields(
			string.Join(" ", parts),
			minutes,
			(uint)hours,
			(uint)days,
			(ushort)months,
			(byte)weekdays,
			parts[2][0] == '*',
			parts[4][0] == '*'
		);
		error = null;
		return true;
	}

	// a comma list of items: *, n, n-m, each with an optional /step. names count from `min` (JAN is 1, SUN is 0).
	private static bool Field(string text, int min, int max, string[]? names, string name, out ulong bits, out string? error)
	{
		bits = 0;
		foreach (var item in text.Split(','))
		{
			var step = 1;
			var halves = item.Split(['/'], 2);
			var range = halves[0];
			var hasStep = halves.Length == 2;
			if (hasStep && (!int.TryParse(halves[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
			{
				error = $"field '{name}': the step in '{item}' must be a number from 1.";
				return false;
			}
			int from, to;
			if (range == "*")
			{
				from = min;
				to = name == "day-of-week" ? 6 : max;
			}
			else
			{
				var ends = range.Split(['-'], 2);
				if (!Value(ends[0], min, max, names, name, out from, out error))
					return false;
				if (ends.Length == 1)
					to = hasStep ? max : from;
				else if (!Value(ends[1], min, max, names, name, out to, out error))
					return false;
				if (ends.Length == 2 && to < from)
				{
					error = $"field '{name}': the range '{range}' runs backwards.";
					return false;
				}
			}
			for (var i = from; i <= to; i += step)
				bits |= 1UL << i;
		}
		error = null;
		return true;
	}

	private static bool Value(string text, int min, int max, string[]? names, string name, out int value, out string? error)
	{
		value = 0;
		if (text.Length == 0)
		{
			error = $"field '{name}' has an empty value.";
			return false;
		}
		if (names is not null)
		{
			for (var i = 0; i < names.Length; i++)
			{
				if (string.Equals(names[i], text, StringComparison.OrdinalIgnoreCase))
				{
					value = i + (name == "month" ? 1 : 0);
					error = null;
					return true;
				}
			}
		}
		if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
		{
			error = text.IndexOfAny(['L', 'W', '#', '?']) >= 0
				? $"field '{name}': '{text}' is not supported (only *, numbers, lists, ranges, steps and names)."
				: $"field '{name}': '{text}' is not a number{(names is null ? "" : " or a name")}.";
			return false;
		}
		if (value < min || value > max)
		{
			error = $"field '{name}': {value} is outside {min}-{max}.";
			return false;
		}
		error = null;
		return true;
	}
}
