using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Nullean.Plumb;

/// <summary>What a call can know about the request it answers, without a service ever seeing HTTP.</summary>
public sealed record RequestContext(ClaimsPrincipal User, TimeProvider Time, CancellationToken Cancellation)
{
	// what a context made by hand (in a test) reads from and writes to: nothing was sent, and what is written can be read back
	private HttpContext? _detached;
	private readonly IHeaderDictionary? _headers;
	private readonly IRequestCookieCollection? _cookies;
	private readonly IHeaderDictionary? _responseHeaders;
	private readonly IResponseCookies? _responseCookies;

	private HttpContext Detached => _detached ??= new DefaultHttpContext();

	/// <summary>The request's headers, whatever the casing of the name.</summary>
	public IHeaderDictionary Headers { get => _headers ?? Detached.Request.Headers; init => _headers = value; }

	/// <summary>The request's cookies.</summary>
	public IRequestCookieCollection Cookies { get => _cookies ?? Detached.Request.Cookies; init => _cookies = value; }

	/// <summary>Headers to answer with. They cannot be changed once a stream has started.</summary>
	public IHeaderDictionary ResponseHeaders { get => _responseHeaders ?? Detached.Response.Headers; init => _responseHeaders = value; }

	/// <summary>Cookies to set or delete with the answer. They cannot be changed once a stream has started.</summary>
	public IResponseCookies ResponseCookies { get => _responseCookies ?? Detached.Response.Cookies; init => _responseCookies = value; }

	/// <summary>The <c>Last-Event-ID</c> a browser sends when it reconnects to a stream: the <c>id</c> of the last event it received.</summary>
	public string? LastEventId => Headers["Last-Event-ID"].FirstOrDefault();

	// the request's services, for the calls Plumb makes on a module's behalf (starting a job); not something a service reaches for
	internal IServiceProvider? Services { get; init; }

	/// <summary>
	/// Whose the request is, when the app says (<see cref="TenancyRegistration.WithTenants"/>); null in an app with one owner. A call that reads or writes data
	/// filters by it, and answers null for what belongs to another tenant.
	/// </summary>
	public string? Tenant { get; init; }

	/// <summary>The version the client changed or deleted, when the module declares one.</summary>
	public string? ExpectedVersion { get; init; }

	/// <summary>The route values of the request. <see cref="Parent{TValue}"/> reads one.</summary>
	public IReadOnlyDictionary<string, object?> Route { get; init; } = new Dictionary<string, object?>();

	/// <summary>
	/// A value of the path the module is under: <c>request.Parent&lt;int&gt;("order")</c> for <c>/orders/{order}/lines</c>. Give the parameter a
	/// route constraint (<c>{order:int}</c>) so a path that does not parse is a 404 and never gets here.
	/// </summary>
	public TValue Parent<TValue>(string name) where TValue : IParsable<TValue> =>
		Route.TryGetValue(name, out var value) && TValue.TryParse(value?.ToString(), CultureInfo.InvariantCulture, out var parsed)
			? parsed
			: throw new InvalidOperationException($"The path has no '{name}' that is a {typeof(TValue).Name}.");
}

/// <summary>One page of a list, and what to ask with for the next: null on the last page.</summary>
public sealed record Paged<T>(IReadOnlyList<T> Items, string? Next = null)
{
	/// <summary>
	/// The cursor of the page before, sent as <c>rel="prev"</c> in the <c>Link</c> header. An empty text is the first page. Null when there is none or
	/// the service cannot tell.
	/// </summary>
	public string? Previous { get; init; }

	/// <summary>
	/// How many items match the query, over all pages. Null unless the service counted, which it should do only when asked (a flag on the query
	/// record), as an exact count can be slow on a large table. Written as <c>total</c> when set.
	/// </summary>
	public long? Total { get; init; }

	/// <summary>
	/// How to reach a numbered page, for a service whose cursor is a position it can compute. Null when it is not (a keyset cursor, the last id of the page
	/// before, says nothing of page 3), and the HTML list then offers the total and the neighbouring pages only. Not written to the JSON.
	/// </summary>
	public PageJump? Jump { get; init; }
}

/// <summary>
/// What a numbered pager needs of a cursor model: the page this is (from 1), how many items a page holds, and the cursor of page <c>n</c>, an empty
/// text for the first. The pager has a page for each <c>Size</c> of <see cref="Paged{T}.Total"/>.
/// </summary>
public sealed record PageJump(int Current, int Size, Func<int, string> Cursor);

/// <summary>One field of a <see cref="Sort{TField}"/> and the direction it sorts in.</summary>
public readonly record struct SortField<TField>(TField Field, bool Descending) where TField : struct, Enum;

/// <summary>
/// The order a list was asked for: <c>?sort=name,-joined</c>, a field name for ascending and a leading <c>-</c> for descending. The members of
/// <typeparamref name="TField"/> are the only fields that may be named, so the whitelist is a type. Plumb reads and checks the names (an unknown
/// one is a 400) and the service applies them with whatever it sorts with. Put one on the query record and give it the order to use when none is asked for.
/// </summary>
#pragma warning disable CA1000 // Sort<PebbleField>.By(...) reads best on the type, and IParsable asks for static members
public sealed class Sort<TField> : IParsable<Sort<TField>> where TField : struct, Enum
{
	private Sort(IReadOnlyList<SortField<TField>> fields) => Fields = fields;

	/// <summary>No order asked for.</summary>
	public static Sort<TField> None { get; } = new([]);

	/// <summary>The fields in the order they were named, the first one the most significant.</summary>
	public IReadOnlyList<SortField<TField>> Fields { get; }

	public bool IsEmpty => Fields.Count == 0;

	/// <summary>An order by the given fields, each ascending.</summary>
	public static Sort<TField> By(params TField[] fields) => new([.. fields.Select(f => new SortField<TField>(f, false))]);

	/// <summary>An order by the given fields.</summary>
	public static Sort<TField> By(params SortField<TField>[] fields) => new([.. fields]);

	/// <summary>The names a client may sort by, as they are written in the query string.</summary>
	public static IReadOnlyList<string> Names { get; } = [.. Enum.GetNames<TField>().Select(Name)];

	/// <summary>The direction a field is sorted in: null when it is not part of the order.</summary>
	public bool? DescendingBy(TField field)
	{
		foreach (var f in Fields)
			if (EqualityComparer<TField>.Default.Equals(f.Field, field))
				return f.Descending;
		return null;
	}

	/// <summary>The order as it is written in a query string, <c>name,-joined</c>.</summary>
	public override string ToString() => string.Join(',', Fields.Select(f => (f.Descending ? "-" : "") + Name(f.Field.ToString())));

	public static Sort<TField> Parse(string s, IFormatProvider? provider) =>
		TryParse(s, provider, out var result) ? result : throw new FormatException($"'{s}' is not a sort by {string.Join(", ", Names)}.");

	public static bool TryParse(string? s, IFormatProvider? provider, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Sort<TField> result)
	{
		result = None;
		if (string.IsNullOrWhiteSpace(s))
			return true;
		var fields = new List<SortField<TField>>();
		foreach (var part in s.Split(','))
		{
			var text = part.Trim();
			var descending = text.StartsWith('-');
			if (descending || text.StartsWith('+'))
				text = text[1..];
			// a number would parse as a member that has no such name
			if (
				text.Length == 0 || !char.IsLetter(text[0]) || !Enum.TryParse<TField>(text, ignoreCase: true, out var field) ||
				!Enum.IsDefined(field) || fields.Any(f => EqualityComparer<TField>.Default.Equals(f.Field, field))
			)
				return false;
			fields.Add(new SortField<TField>(field, descending));
		}
		result = new Sort<TField>(fields);
		return true;
	}

	private static string Name(string member) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(member);
}
#pragma warning restore CA1000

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

	/// <summary>An order: <c>?sort=name,-joined</c>. A name that is not a member of the enum is refused, with the names that are allowed.</summary>
	public Sort<TField> Order<TField>(string name, Sort<TField> current) where TField : struct, Enum
	{
		if (!query.TryGetValue(name, out var values) || values.ToString() is not { Length: > 0 } text)
			return current;
		if (Sort<TField>.TryParse(text, null, out var sort))
			return sort;
		_errors.Add(Violation.Error(name, $"Sort by {string.Join(", ", Sort<TField>.Names)}; start a name with - for descending."));
		return current;
	}

	public TEnum? OptionalChoice<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		query.TryGetValue(name, out var values) && values.ToString().Length > 0 ? Choice(name, current ?? default) : current;

	/// <summary>Checks <c>?limit=</c> against the most an operation allows: null when it is absent or within it.</summary>
	internal Violation? Limit(int max)
	{
		if (!query.TryGetValue("limit", out var values) || values.ToString() is not { Length: > 0 } text)
			return null;
		return !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit < 1 || limit > max
			? Violation.Error("limit", $"Ask for a whole number from 1 to {max.ToString(CultureInfo.InvariantCulture)}.")
			: null;
	}

	/// <summary>A <c>[Flags]</c> enum from a repeated key, <c>?access=Read&amp;access=Write</c>, or from names joined by commas.</summary>
	public TEnum Flags<TEnum>(string name, TEnum current) where TEnum : struct, Enum => ReadFlags(name, current, out var value) ? value ?? default : current;

	public TEnum? OptionalFlags<TEnum>(string name, TEnum? current) where TEnum : struct, Enum =>
		ReadFlags(name, current ?? default, out var value) ? value : current;

	// false when the key is absent or names something that is not a flag; the value is null when it is there with nothing in it
	private bool ReadFlags<TEnum>(string name, TEnum current, out TEnum? value) where TEnum : struct, Enum
	{
		value = current;
		if (!query.TryGetValue(name, out var values))
			return false;
		var names = values.SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct().ToList();
		if (names.Count == 0)
		{
			value = null;
			return true;
		}
		if (
			names.Any(n => !Enum.TryParse<TEnum>(n, ignoreCase: true, out var one) || !Enum.IsDefined(one)) ||
			!Enum.TryParse<TEnum>(string.Join(',', names), ignoreCase: true, out var all)
		)
		{
			Invalid(name);
			return false;
		}
		value = all;
		return true;
	}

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
public sealed record QueryBinder<TQuery>(Func<QueryReader, TQuery> Bind) where TQuery : class
{
	/// <summary>What <see cref="Bind"/> reads, for the description of the route.</summary>
	public IReadOnlyList<QueryParameter> Parameters { get; init; } = [];
}

/// <summary>One field of a query record, as a description names it. The generated <c>AddModules()</c> writes these.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class QueryParameter
{
	private QueryParameter(string name, ParameterInfo parameter) => (Name, Parameter) = (name, parameter);

	public string Name { get; }

	internal ParameterInfo Parameter { get; }

	/// <summary>The type it is read as, for a page that builds a search form.</summary>
	public Type ValueType => Parameter.ParameterType;

	/// <summary>The names an enum takes, or the values a list may hold; null for anything else.</summary>
	public IReadOnlyList<string>? Options { get; private init; }

	/// <summary>It takes several of its <see cref="Options"/> at once: a list, or a <c>[Flags]</c> enum.</summary>
	public bool Multiple { get; private init; }

	internal Action<DescribedTypes>? Register { get; private init; }

	public static QueryParameter Of<TValue>(string name) => new(name, Shape<TValue>.Parameter);

	public static QueryParameter Sorted<TField>(string name) where TField : struct, Enum => new(name, Shape<string>.Parameter) { Options = Sort<TField>.Names };

	public static QueryParameter Choice<TEnum>(string name) where TEnum : struct, Enum =>
		new(name, Shape<TEnum>.Parameter) { Register = static types => types.Choice<TEnum>(), Options = Enum.GetNames<TEnum>() };

	/// <summary>A list of strings that may hold any of <paramref name="options"/>.</summary>
	public static QueryParameter Many(string name, params string[] options) => new(name, Shape<string[]>.Parameter) { Options = options, Multiple = true };

	/// <summary>A <c>[Flags]</c> enum, whose <paramref name="flags"/> are the names that stand for one flag each.</summary>
	public static QueryParameter Flags<TEnum>(string name, params string[] flags) where TEnum : struct, Enum =>
		new(name, Shape<TEnum>.Parameter) { Register = static types => types.Choice<TEnum>(), Options = flags, Multiple = true };

	// ApiExplorer describes a parameter by the one that would have bound it
	private static class Shape<TValue>
	{
		public static ParameterInfo Parameter { get; } = ((Action<TValue>)Query).Method.GetParameters()[0];

		private static void Query([FromQuery] TValue value)
		{ }
	}
}
