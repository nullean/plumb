using System.ComponentModel;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Nullean.Plumb.Html;

/// <summary>
/// Reads posted fields onto a value, by hand, so no reflection is needed. A field that was not sent keeps what the value already had,
/// which is what lets an edit leave the properties its form does not show. The generated code calls this.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class FormReader(IFormCollection form)
{
	/// <summary>The button that adds or removes a row posts this: <c>add:Lines</c> or <c>remove:Lines:2</c>.</summary>
	internal const string RowField = "_row";

	/// <summary>In a row of a variant list: the type it was shown as, and the type chosen for it.</summary>
	internal const string KindField = "_kind";
	internal const string TypeField = "_type";

	private const int MaxRows = 200;

	private readonly List<Violation> _errors = [];
	private readonly Dictionary<string, IReadOnlyList<string>> _rows = [];
	private readonly string? _row = form[RowField] is [{ Length: > 0 } row] ? row : null;

	// the inputs of a row are named by its key and its errors by its position, which differ once a row is removed
	private string _name = "";
	private string _path = "";

	/// <summary>What was read, with what could not be.</summary>
	public FormRead<T> Result<T>(T value) => new(value, _errors) { Rows = _rows, Redisplay = _row is not null };

	// a textarea sends CR LF, which would count double against a length rule and differ from the same text sent as JSON
	private static string Lines(StringValues values) => values.ToString().Replace("\r\n", "\n");

	private bool TryGet(string name, out StringValues values) => form.TryGetValue(_name + name, out values);

	/// <summary>
	/// A file input: the file that was posted and kept, or what the value had when none was chosen. Only a file that went through the store is believed: a text field of
	/// the same name says nothing.
	/// </summary>
	public StoredFile File(string name, StoredFile current) => OptionalFile(name, current) ?? current;

	public StoredFile? OptionalFile(string name, StoredFile? current) =>
		form is StoredForm stored && stored.Saved.TryGetValue(_name + name, out var file) ? file : current;

	public string Text(string name, string current) => TryGet(name, out var values) ? Lines(values) : current;

	public string? OptionalText(string name, string? current) => !TryGet(name, out var values) ? current : Lines(values) is { Length: > 0 } text ? text : null;

	/// <summary>A password: its input is never filled in, so one left blank keeps what there was.</summary>
	public string Secret(string name, string current) => TryGet(name, out var values) && Lines(values) is { Length: > 0 } text ? text : current;

	public string? OptionalSecret(string name, string? current) => TryGet(name, out var values) && Lines(values) is { Length: > 0 } text ? text : current;

	public TValue Value<TValue>(string name, TValue current) where TValue : IParsable<TValue>
	{
		if (!TryGet(name, out var values))
			return current;
		if (TryParse(values.ToString(), current, out var value))
			return value;
		Invalid(name);
		return current;
	}

	public TValue? Optional<TValue>(string name, TValue? current) where TValue : struct, IParsable<TValue>
	{
		if (!TryGet(name, out var values))
			return current;
		if (values.ToString().Length == 0)
			return null;
		if (TryParse(values.ToString(), current ?? default, out var value))
			return value;
		Invalid(name);
		return current;
	}

	// an input for a date and time has no offset, so what it sends back is a clock time in the time zone of the user where the app says
	// what it is, and otherwise in the offset the value already had
	private static bool TryParse<TValue>(string text, TValue current, out TValue value) where TValue : IParsable<TValue>
	{
		if (
			current is DateTimeOffset stored && DateTime.TryParse(
				text,
				CultureInfo.InvariantCulture,
				DateTimeStyles.RoundtripKind,
				out var clock
			) && clock.Kind == DateTimeKind.Unspecified
		)
		{
			var zone = FormTimeZone.Zone;
			// a clock time the zone skips (the hour a change to summer time leaves out) never happened
			if (zone is not null && zone.IsInvalidTime(clock))
			{
				value = current;
				return false;
			}
			// a value nobody has set has the offset of UTC; the first and last days of the calendar do not fit every offset
			var offset = zone?.GetUtcOffset(clock) ?? stored.Offset;
			var ticks = clock.Ticks - offset.Ticks;
			if (ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks && new DateTimeOffset(clock, offset) is TValue moment)
			{
				value = moment;
				return true;
			}
			value = current;
			return false;
		}
		// a date input has no time: the one the value had stays
		if (
			current is DateTime had && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
			day.ToDateTime(TimeOnly.FromDateTime(had), had.Kind) is TValue kept
		)
		{
			value = kept;
			return true;
		}
		var parsed = TValue.TryParse(text, CultureInfo.InvariantCulture, out var result);
		value = parsed ? result! : current;
		return parsed;
	}

	public bool Flag(string name, bool current) => TryGet(name, out var values) ? values.Contains("true") || values.Contains("on") : current;

	public TEnum Choice<TEnum>(string name, TEnum current) where TEnum : struct, Enum
	{
		if (!TryGet(name, out var values))
			return current;
		if (Enum.TryParse<TEnum>(values.ToString(), out var value) && Enum.IsDefined(value))
			return value;
		Invalid(name);
		return current;
	}

	public TEnum? OptionalChoice<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		!TryGet(name, out var values) ? current : values.ToString().Length == 0 ? null : Choice(name, current ?? default);

	/// <summary>A <c>[Flags]</c> enum from a group of checkboxes: every box checked is a flag set.</summary>
	public TEnum Flags<TEnum>(string name, TEnum current) where TEnum : struct, Enum => ReadFlags(name, current, out var value) ? value ?? default : current;

	/// <summary>As <see cref="Flags{TEnum}"/>, null when no box is checked.</summary>
	public TEnum? OptionalFlags<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		ReadFlags(name, current ?? default, out var value) ? value : current;

	// false when the group was not on the form or holds a name that is not a flag; the value is null when no box was checked
	private bool ReadFlags<TEnum>(string name, TEnum current, out TEnum? value) where TEnum : struct, Enum
	{
		value = current;
		if (!TryGet(name, out var values))
			return false;
		var names = values.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).Distinct().ToList();
		if (names.Count == 0)
		{
			value = null;
			return true;
		}
		// each name on its own, so that "Read, Write" or a number that happens to be a member is no more than one box can send
		if (names.Any(n => n.Contains(',', StringComparison.Ordinal) || !Enum.TryParse<TEnum>(n, out var one) || !Enum.IsDefined(one)))
		{
			Invalid(name);
			return false;
		}
		if (!Enum.TryParse<TEnum>(string.Join(',', names), out var all))
		{
			Invalid(name);
			return false;
		}
		value = all;
		return true;
	}

	/// <summary>The boxes checked in a group of choices, each of them one of <paramref name="allowed"/>; null when the form did not show the group.</summary>
	public List<string>? Selection(string name, IReadOnlyList<string> allowed)
	{
		if (!TryGet(name, out var values))
			return null;
		var chosen = values.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).Distinct().ToList();
		if (chosen.RemoveAll(v => !allowed.Contains(v)) > 0)
			Invalid(name);
		return chosen;
	}

	/// <summary>The flags of <paramref name="flags"/> that <paramref name="value"/> has, by name: what a group of checkboxes checks.</summary>
	public static IReadOnlyList<string> Flagged<TEnum>(TEnum? value, params TEnum[] flags) where TEnum : struct, Enum =>
		value is { } set ? [.. flags.Where(f => set.HasFlag(f)).Select(f => f.ToString())] : [];

	/// <summary>A record inside the value.</summary>
	public T Record<T>(string name, T? current, Func<T> empty, Func<FormReader, T, T> read) where T : class =>
		Within(name + ".", name + ".", current ?? empty(), read);

	/// <summary>A record that may be absent: one left blank is null.</summary>
	public T? OptionalRecord<T>(string name, T? current, Func<T> empty, Func<FormReader, T, T> read) where T : class
	{
		var prefix = _name + name + ".";
		if (!form.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal)))
			return current;
		if (Blank(_name + name))
			return null;
		var value = Record(name, current, empty, read);
		return value.Equals(empty()) ? null : value;
	}

	/// <summary>A collection, one row per item; null when the form did not show it.</summary>
	public List<T>? Rows<T>(string name, IEnumerable<T>? current, Func<T> empty, Func<FormReader, T, T> read, bool scalar)
	{
		var list = _name + name;
		if (Posted(name, _row == "add:" + list) is not { } keys)
			return null;

		var stored = current?.ToArray() ?? [];
		var items = new List<T>();
		var kept = new List<string>();
		var separator = scalar ? "" : ".";
		foreach (var key in keys)
		{
			var existing = Stored(key, stored.Length, out var at);
			// a row someone added and then left alone is not an item
			if (!existing && _row is null && Blank($"{list}[{key}]"))
				continue;
			items.Add(Within($"{name}[{key}]{separator}", $"{name}[{items.Count}]{separator}", existing ? stored[at] : empty(), read));
			kept.Add(key);
		}
		_rows[list] = kept;
		return items;
	}

	/// <summary>A collection whose rows are of different types; null when the form did not show it.</summary>
	public List<T>? Variants<T>(string name, IEnumerable<T>? current, IReadOnlyList<Variant<T>> variants)
	{
		var list = _name + name;
		var adding = "add:" + list + ":";
		var added = _row is not null && _row.StartsWith(adding, StringComparison.Ordinal) ? variants.FirstOrDefault(v => v.Key == _row[adding.Length..]) : null;
		if (Posted(name, added is not null) is not { } keys)
			return null;

		var stored = current?.ToArray() ?? [];
		var items = new List<T>();
		var kept = new List<string>();
		foreach (var key in keys)
		{
			var existing = Stored(key, stored.Length, out var at);
			var was = existing ? variants.FirstOrDefault(v => v.Is(stored[at])) : null;
			var row = $"{list}[{key}].";
			var chosen = form.TryGetValue(row + TypeField, out var type) || form.TryGetValue(row + KindField, out type)
				? variants.FirstOrDefault(v => v.Key == type.ToString())
				// only the row just added has not said yet
				: added is not null && key == keys[^1] ? added : was;
			if (chosen is null)
			{
				if (form.ContainsKey(row + TypeField) || form.ContainsKey(row + KindField))
					_errors.Add(Violation.Error($"{_path}{name}[{items.Count}]", "That is not a type of this list."));
				// a value the form has no fields for stays as it is
				if (!existing)
					continue;
				items.Add(stored[at]);
				kept.Add(key);
				continue;
			}
			if (!existing && _row is null && chosen.HasFields && Blank($"{list}[{key}]"))
				continue;
			var value = Within($"{name}[{key}].", $"{name}[{items.Count}].", existing ? stored[at] : default, (reader, item) => chosen.Read(reader, item)!);
			items.Add(value!);
			kept.Add(key);
		}
		_rows[list] = kept;
		return items;
	}

	// the keys of the rows a list was posted with, after the button that was pressed; null when the form did not show it
	private List<string>? Posted(string name, bool add)
	{
		var list = _name + name;
		if (!form.TryGetValue(list + ".Index", out var posted) && !add)
			return null;

		var keys = posted.OfType<string>().Where(k => k.Length > 0).Distinct().ToList();
		if (_row is not null && _row.StartsWith("remove:" + list + ":", StringComparison.Ordinal))
			_ = keys.Remove(_row[("remove:".Length + list.Length + 1)..]);
		if (add)
			keys.Add(NewKey(keys));
		if (keys.Count > MaxRows)
		{
			_errors.Add(Violation.Error(_path + name, $"No more than {MaxRows} rows."));
			keys.RemoveRange(MaxRows, keys.Count - MaxRows);
		}
		return keys;
	}

	private static bool Stored(string key, int count, out int at) => int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out at) && at < count;

	private static string NewKey(List<string> keys)
	{
		var next = keys.Count;
		while (keys.Contains("n" + next.ToString(CultureInfo.InvariantCulture)))
			next++;
		return "n" + next.ToString(CultureInfo.InvariantCulture);
	}

	private bool Blank(string prefix) =>
		form
			.Where(f => f.Key == prefix || f.Key.StartsWith(prefix + ".", StringComparison.Ordinal) || f.Key.StartsWith(prefix + "[", StringComparison.Ordinal))
			.Where(f => !f.Key.EndsWith(".Index", StringComparison.Ordinal))
			.Where(f => !f.Key.EndsWith("." + KindField, StringComparison.Ordinal) && !f.Key.EndsWith("." + TypeField, StringComparison.Ordinal))
			.All(f => f.Value.All(v => v is null or "" or "false"));

	private T Within<T>(string name, string path, T current, Func<FormReader, T, T> read)
	{
		var (outerName, outerPath) = (_name, _path);
		(_name, _path) = (outerName + name, outerPath + path);
		try
		{
			return read(this, current);
		}
		finally
		{
			(_name, _path) = (outerName, outerPath);
		}
	}

	private void Invalid(string name) => _errors.Add(Violation.Error(_path + name, "That is not a valid value."));

	/// <summary>A value as an input shows it and as this reader reads it back.</summary>
	public static string? Format(object? value) => value switch
	{
		null => null,
		bool flag => flag ? "true" : "false",
		DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
		TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
		DateTime moment => moment.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
		// with its offset, which a page shows and an input leaves out
		DateTimeOffset moment =>
			(FormTimeZone.Zone is { } zone ? TimeZoneInfo.ConvertTime(moment, zone) : moment).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
		IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
		_ => value.ToString()
	};
}
