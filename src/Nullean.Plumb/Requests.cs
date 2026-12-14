using System.ComponentModel;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb;

/// <summary>What a call can know about the request it answers, without a service ever seeing HTTP.</summary>
public sealed record RequestContext(ClaimsPrincipal User, TimeProvider Time, CancellationToken Cancellation)
{
	/// <summary>The version the client changed or deleted, when the module declares one.</summary>
	public string? ExpectedVersion { get; init; }
}

/// <summary>One page of a list, and what to ask with for the next: null on the last page.</summary>
public sealed record Paged<T>(IReadOnlyList<T> Items, string? Next = null);

/// <summary>Reads a query string onto a record by hand, so no reflection is needed. The generated binders call this.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class QueryReader(IQueryCollection query)
{
	private readonly List<Violation> _errors = [];

	public IReadOnlyList<Violation> Errors => _errors;

	public string Text(string name, string current) => query.TryGetValue(name, out var values) ? values.ToString() : current;

	public string? OptionalText(string name, string? current) =>
		!query.TryGetValue(name, out var values) ? current : values.ToString() is { Length: > 0 } text ? text : null;

	public TValue Value<TValue>(string name, TValue current) where TValue : IParsable<TValue> =>
		query.TryGetValue(name, out var values) && values.ToString() is { Length: > 0 } text ? Parsed(name, text, current) : current;

	public TValue? Optional<TValue>(string name, TValue? current) where TValue : struct, IParsable<TValue> =>
		query.TryGetValue(name, out var values) && values.ToString() is { Length: > 0 } text ? Parsed(name, text, current ?? default) : current;

	// a checked box sends its value; a hidden "false" may come with it
	public bool Flag(string name, bool current) => query.TryGetValue(name, out var values) ? values.Contains("true") || values.Contains("on") : current;

	public TEnum Choice<TEnum>(string name, TEnum current) where TEnum : struct, Enum
	{
		if (!query.TryGetValue(name, out var values) || values.ToString() is not { Length: > 0 } text)
			return current;
		if (Enum.TryParse<TEnum>(text, ignoreCase: true, out var value) && Enum.IsDefined(value))
			return value;
		Invalid(name);
		return current;
	}

	public TEnum? OptionalChoice<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		query.TryGetValue(name, out var values) && values.ToString().Length > 0 ? Choice(name, current ?? default) : current;

	/// <summary>A repeated key: <c>?tag=a&amp;tag=b</c>. Null when there is none.</summary>
	public IReadOnlyList<string>? Texts(string name) =>
		query.TryGetValue(name, out var values) ? [.. values.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!)] : null;

	private TValue Parsed<TValue>(string name, string text, TValue current) where TValue : IParsable<TValue>
	{
		if (TValue.TryParse(text, CultureInfo.InvariantCulture, out var value))
			return value;
		Invalid(name);
		return current;
	}

	private void Invalid(string name) => _errors.Add(Violation.Error(name, "That is not a valid value."));
}

/// <summary>How one query record is read. The generated <c>AddModules()</c> registers one per <c>Query&lt;T&gt;()</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record QueryBinder<TQuery>(Func<QueryReader, TQuery> Bind) where TQuery : class;
