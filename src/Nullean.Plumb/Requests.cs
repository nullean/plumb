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

	/// <summary>The names an enum takes; null for anything else.</summary>
	public IReadOnlyList<string>? Options { get; private init; }

	internal Action<DescribedTypes>? Register { get; private init; }

	public static QueryParameter Of<TValue>(string name) => new(name, Shape<TValue>.Parameter);

	public static QueryParameter Choice<TEnum>(string name) where TEnum : struct, Enum =>
		new(name, Shape<TEnum>.Parameter) { Register = static types => types.Choice<TEnum>(), Options = Enum.GetNames<TEnum>() };

	// ApiExplorer describes a parameter by the one that would have bound it
	private static class Shape<TValue>
	{
		public static ParameterInfo Parameter { get; } = ((Action<TValue>)Query).Method.GetParameters()[0];

		private static void Query([FromQuery] TValue value)
		{ }
	}
}
