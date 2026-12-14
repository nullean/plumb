using System.Text;

namespace Nullean.Plumb.Html.SourceGenerators;

// A [RegularExpression] as the pattern attribute of an input. A browser compiles that with the v flag, which refuses spellings
// .NET takes (a literal '-' at the end of a class, an escaped '-' outside one) and reads some escapes differently (\w and \b
// are ASCII there). A browser must not refuse what the server accepts, so what cannot be said the same way is not said at all.
internal static class Patterns
{
	private const string Syntax = "^$\\.*+?()[]{}|/";
	private const string Punctuators = "&-!#%,:;<=>@`~";

	public static string? ForBrowser(string pattern)
	{
		var result = new StringBuilder();
		var depth = 0;
		for (var i = 0; i < pattern.Length; i++)
		{
			var c = pattern[i];
			switch (c)
			{
				case '\\':
					if (i + 1 >= pattern.Length || Escape(pattern[++i], inClass: false) is not { } escaped)
						return null;
					result.Append(escaped);
					break;
				case '[':
					if (Class(pattern, ref i) is not { } set)
						return null;
					result.Append(set);
					break;
				case '(':
					depth++;
					result.Append(c);
					if (i + 1 >= pattern.Length || pattern[i + 1] != '?')
						break;
					// a group that captures nothing, and looking ahead or behind; names and options are spelled differently
					var group = new[] { "?:", "?=", "?!", "?<=", "?<!" }.FirstOrDefault(g => string.CompareOrdinal(pattern, i + 1, g, 0, g.Length) == 0);
					if (group is null)
						return null;
					result.Append(group);
					i += group.Length;
					break;
				case ')':
					if (--depth < 0)
						return null;
					result.Append(c);
					break;
				case '{':
					// {2}, {2,} and {2,5} count; anything else is a brace to .NET and an error to a browser
					var end = Count(pattern, i);
					if (end < 0)
						result.Append("\\{");
					else
					{
						result.Append(pattern, i, end - i + 1);
						i = end;
					}
					break;
				case '}':
				case ']':
					result.Append('\\').Append(c);
					break;
				default:
					result.Append(c);
					break;
			}
		}
		return depth == 0 ? result.ToString() : null;
	}

	private static string? Escape(char c, bool inClass) => c switch
	{
		'd' or 'D' or 's' or 'S' or 'n' or 'r' or 't' => "\\" + c,
		'-' => inClass ? "\\-" : "-",
		_ when Syntax.IndexOf(c) >= 0 => "\\" + c,
		_ when Punctuators.IndexOf(c) >= 0 => inClass ? "\\" + c : c.ToString(),
		_ => null
	};

	// from the '[' at i to its ']', leaving i there
	private static string? Class(string pattern, ref int i)
	{
		var result = new StringBuilder("[");
		var at = i + 1;
		if (at < pattern.Length && pattern[at] == '^')
		{
			result.Append('^');
			at++;
		}
		// a ']' that comes first is a character to .NET
		if (at >= pattern.Length || pattern[at] == ']')
			return null;
		// whether the last thing written was one character, which a '-' can start a range from
		var single = false;
		for (; at < pattern.Length; at++)
		{
			var c = pattern[at];
			if (c == ']')
			{
				i = at;
				return result.Append(']').ToString();
			}
			// a class within a class is subtraction to .NET
			if (c == '[')
				return null;
			if (c == '-' && single && at + 1 < pattern.Length && pattern[at + 1] != ']')
			{
				var to = pattern[++at];
				string? last;
				if (to == '\\')
					last = at + 1 < pattern.Length && pattern[at + 1] is not ('d' or 'D' or 's' or 'S') ? Escape(pattern[++at], inClass: true) : null;
				else
					last = to == '[' ? null : Literal(to);
				if (last is null)
					return null;
				result.Append('-').Append(last);
				single = false;
				continue;
			}
			if (c == '\\')
			{
				if (at + 1 >= pattern.Length || Escape(pattern[++at], inClass: true) is not { } escaped)
					return null;
				result.Append(escaped);
				single = pattern[at] is not ('d' or 'D' or 's' or 'S');
				continue;
			}
			result.Append(Literal(c));
			single = true;
		}
		return null;
	}

	private static string Literal(char c) => Syntax.IndexOf(c) >= 0 || Punctuators.IndexOf(c) >= 0 ? "\\" + c : c.ToString();

	// where the '}' of a count that starts at 'at' is, or -1
	private static int Count(string pattern, int at)
	{
		var i = at + 1;
		var digits = i;
		while (i < pattern.Length && char.IsDigit(pattern[i]))
			i++;
		if (i == digits)
			return -1;
		if (i < pattern.Length && pattern[i] == ',')
		{
			i++;
			while (i < pattern.Length && char.IsDigit(pattern[i]))
				i++;
		}
		return i < pattern.Length && pattern[i] == '}' ? i : -1;
	}
}
