using System.Collections;
using System.Text;

namespace Nullean.Plumb.Html;

/// <summary>
/// Attributes of your own on what a helper writes: <c>@f.Input(n =&gt; n.Title, attributes: new() { ["placeholder"] = "Title" })</c>.
/// One replaces what Plumb would have written under that name, and a null one takes it away. <c>name</c>, <c>id</c> and
/// <c>value</c> are what a posted form is read by, so they are Plumb's.
/// </summary>
public sealed class Attributes : IEnumerable<KeyValuePair<string, string?>>
{
	// written bare, as required and checked are
	internal const string Bare = "\0";

	private readonly List<KeyValuePair<string, string?>> _all = [];

	public string? this[string name]
	{
		get => _all.FirstOrDefault(a => Same(a.Key, name)).Value;
		set
		{
			Check(name);
			_ = _all.RemoveAll(a => Same(a.Key, name));
			_all.Add(new(name, value));
		}
	}

	public void Add(string name, string? value) => this[name] = value;

	public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => _all.GetEnumerator();

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	// Plumb's attributes, then yours, each name once: a browser would keep the first of two
	internal static string Write(Attributes? own, params ReadOnlySpan<(string Name, string? Value)> defaults)
	{
		var text = new StringBuilder();
		foreach (var (name, value) in defaults)
		{
			if (own?._all.Any(a => Same(a.Key, name)) != true)
				Append(text, name, value);
		}
		foreach (var (name, value) in own?._all ?? [])
			Append(text, name, value);
		return text.ToString();
	}

	/// <summary>Only those that htmx reads, or only the others.</summary>
	internal Attributes Where(bool htmx)
	{
		var some = new Attributes();
		some._all.AddRange(_all.Where(a => a.Key.StartsWith("hx-", StringComparison.OrdinalIgnoreCase) == htmx));
		return some;
	}

	private static void Append(StringBuilder text, string name, string? value)
	{
		if (value is null)
			return;
		_ = text.Append(' ').Append(name);
		if (value != Bare)
			_ = text.Append("=\"").Append(Markup.Encode(value)).Append('"');
	}

	private static bool Same(string one, string other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);

	// a name is written as it is, so it may hold nothing that ends it
	private static void Check(string name)
	{
		if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.' or '@'))
			throw new ArgumentException($"'{name}' is not an attribute name.", nameof(name));
		if (Same(name, "name") || Same(name, "id") || Same(name, "value"))
			throw new ArgumentException($"'{name}' is how a posted form is read, so it is not yours to set.", nameof(name));
	}
}
