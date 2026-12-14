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
	private readonly List<Violation> _errors = [];

	public IReadOnlyList<Violation> Errors => _errors;

	// a textarea sends CR LF, which would count double against a length rule and differ from the same text sent as JSON
	private static string Lines(StringValues values) => values.ToString().Replace("\r\n", "\n");

	public string Text(string name, string current) => form.TryGetValue(name, out var values) ? Lines(values) : current;

	public string? OptionalText(string name, string? current) =>
		!form.TryGetValue(name, out var values) ? current : Lines(values) is { Length: > 0 } text ? text : null;

	public TValue Value<TValue>(string name, TValue current) where TValue : IParsable<TValue>
	{
		if (!form.TryGetValue(name, out var values))
			return current;
		if (TValue.TryParse(values.ToString(), CultureInfo.InvariantCulture, out var value))
			return value;
		Invalid(name);
		return current;
	}

	public TValue? Optional<TValue>(string name, TValue? current) where TValue : struct, IParsable<TValue>
	{
		if (!form.TryGetValue(name, out var values))
			return current;
		if (values.ToString().Length == 0)
			return null;
		if (TValue.TryParse(values.ToString(), CultureInfo.InvariantCulture, out var value))
			return value;
		Invalid(name);
		return current;
	}

	public bool Flag(string name, bool current) => form.TryGetValue(name, out var values) ? values.Contains("true") || values.Contains("on") : current;

	public TEnum Choice<TEnum>(string name, TEnum current) where TEnum : struct, Enum
	{
		if (!form.TryGetValue(name, out var values))
			return current;
		if (Enum.TryParse<TEnum>(values.ToString(), out var value) && Enum.IsDefined(value))
			return value;
		Invalid(name);
		return current;
	}

	public TEnum? OptionalChoice<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		!form.TryGetValue(name, out var values) ? current : values.ToString().Length == 0 ? null : Choice(name, current ?? default);

	private void Invalid(string name) => _errors.Add(Violation.Error(name, "That is not a valid value."));

	/// <summary>A value as an input shows it and as this reader reads it back.</summary>
	public static string? Format(object? value) => value switch
	{
		null => null,
		bool flag => flag ? "true" : "false",
		DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
		TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
		DateTime moment => moment.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
		IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
		_ => value.ToString()
	};
}
