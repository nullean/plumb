using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Nullean.Plumb;

/// <summary>How a key is read from route values and written back to them. The generator writes it.</summary>
/// <param name="Parts">The name of each value, in order: <c>id</c> for a key that is one value.</param>
/// <param name="Read">The key from its values; a null value is left at its default. False when one cannot be parsed.</param>
/// <param name="Write">The values of a key.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record RouteKey<TId>(IReadOnlyList<string> Parts, RouteKey<TId>.Reader Read, Func<TId, IReadOnlyList<string?>> Write)
{
	public delegate bool Reader(IReadOnlyList<string?> values, out TId key);
}

/// <summary>What the generated key readers are made of.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RouteKey
{
	/// <summary>The key of a resource there is one of: no value, and no segment in the path.</summary>
	public static RouteKey<Singleton> OfSingleton() =>
		new(
			[],
			static (_, out key) =>
			{
				key = default;
				return true;
			},
			static _ => []
		);

	/// <summary>A key that is one value.</summary>
	public static RouteKey<TId> Of<TId>() where TId : IParsable<TId> =>
		new(["id"], static (values, out key) => TId.TryParse(values[0], null, out key!), static id => [id?.ToString()]);

	/// <summary>One part of a composite key.</summary>
	public static bool Part<TValue>(string? text, out TValue value) where TValue : IParsable<TValue>
	{
		if (text is not null)
			return TValue.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out value!);
		value = default!;
		return true;
	}
}

// a module's pattern and key together: which values come from the parent's path, and which make the item's own
internal sealed class ModuleKey<TId>
{
	private readonly RouteKey<TId> _key;
	private readonly bool[] _inPattern;

	public ModuleKey(RouteKey<TId> key, string pattern, Type module)
	{
		_key = key;
		var parameters = RoutePatternFactory.Parse(pattern).Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_inPattern = [.. key.Parts.Select(parameters.Contains)];
		Parents = _inPattern.Any(p => p);
		var own = key.Parts.Where((_, i) => !_inPattern[i]).ToArray();
		if (own.Length == 0 && key.Parts.Count > 0)
			throw new InvalidOperationException($"{module.Name}: every part of the key is in '{pattern}', which leaves an item no route of its own.");
		ItemTemplate = string.Concat(own.Select(p => $"/{{{p}}}"));
	}

	/// <summary><c>/{id}</c>, or a segment for each part of the key that the pattern does not already name.</summary>
	public string ItemTemplate { get; }

	/// <summary>The one value called <c>id</c>.</summary>
	public bool IsId => _key.Parts is ["id"] && !_inPattern[0];

	/// <summary>The pattern names some of the key.</summary>
	public bool Parents { get; }

	public bool TryRead(HttpContext context, out TId id) => _key.Read([.. _key.Parts.Select(p => context.Request.RouteValues[p]?.ToString())], out id);

	/// <summary>A key sent as one value, for a module whose key is one.</summary>
	public bool TryParse(string value, out TId id) => _key.Read([value], out id);

	/// <summary>The key with the parts the path names taken from it: what was sent cannot put an item under another parent.</summary>
	public bool TryPlace(HttpContext context, TId? sent, out TId id)
	{
		var values = sent is null ? new string?[_key.Parts.Count] : [.. _key.Write(sent)];
		for (var i = 0; i < values.Length; i++)
		{
			if (_inPattern[i])
				values[i] = context.Request.RouteValues[_key.Parts[i]]?.ToString();
		}
		return _key.Read(values, out id);
	}

	/// <summary>An item's own segments, escaped: <c>/7</c>.</summary>
	public string Item(TId id) => string.Concat(_key.Write(id).Where((_, i) => !_inPattern[i]).Select(v => "/" + Uri.EscapeDataString(v ?? "")));
}

internal static partial class Paths
{
	// {name}, {name:int}, {*name}, {name?}: the parameters of a module's path, with what the request matched
	[GeneratedRegex(@"\{\*{0,2}(?<name>[^{}:=?*]+)(?:[:=?](?:[^{}]|\{\{|\}\}|\{[^{}]*\})*)?\}")]
	private static partial Regex Parameter();

	public static string Fill(string path, Func<string, string?> value) =>
		path.Contains('{', StringComparison.Ordinal)
			? Parameter().Replace(path, m => value(m.Groups["name"].Value) is { } text ? Uri.EscapeDataString(text) : m.Value)
			: path;
}
