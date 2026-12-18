using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace Nullean.Plumb.Content;

/// <summary>
/// Colours the code of fenced blocks as the page is made, with no script and no dependency: each token is a <c>&lt;span class="tok-…"&gt;</c> that the default
/// stylesheet colours for light and dark, and that an app's own sheet can colour its own way. It knows the shape of a language (comments, strings, numbers, words that
/// are keywords), not its grammar, so it is right for reading and wrong for nothing that matters: every character of the code is kept, in order, and escaped.
/// </summary>
internal static class Highlighter
{
	private sealed record Language(
		string[] Keywords,
		string[] LineComments,
		(string Open, string Close)[] BlockComments,
		char[] Quotes,
		bool IgnoreCase = false
	);

	private static readonly string[] Cs =
	[
		"abstract",
		"as",
		"async",
		"await",
		"base",
		"bool",
		"break",
		"byte",
		"case",
		"catch",
		"char",
		"checked",
		"class",
		"const",
		"continue",
		"decimal",
		"default",
		"delegate",
		"do",
		"double",
		"else",
		"enum",
		"event",
		"explicit",
		"extern",
		"false",
		"finally",
		"fixed",
		"float",
		"for",
		"foreach",
		"get",
		"goto",
		"if",
		"implicit",
		"in",
		"init",
		"int",
		"interface",
		"internal",
		"is",
		"lock",
		"long",
		"namespace",
		"new",
		"null",
		"object",
		"operator",
		"out",
		"override",
		"params",
		"partial",
		"private",
		"protected",
		"public",
		"readonly",
		"record",
		"ref",
		"required",
		"return",
		"sbyte",
		"sealed",
		"set",
		"short",
		"sizeof",
		"static",
		"string",
		"struct",
		"switch",
		"this",
		"throw",
		"true",
		"try",
		"typeof",
		"uint",
		"ulong",
		"unchecked",
		"unsafe",
		"ushort",
		"using",
		"var",
		"virtual",
		"void",
		"volatile",
		"when",
		"where",
		"while",
		"with",
		"yield"
	];

	private static readonly string[] Js =
	[
		"async",
		"await",
		"break",
		"case",
		"catch",
		"class",
		"const",
		"continue",
		"default",
		"delete",
		"do",
		"else",
		"export",
		"extends",
		"false",
		"finally",
		"for",
		"from",
		"function",
		"if",
		"import",
		"in",
		"instanceof",
		"interface",
		"let",
		"new",
		"null",
		"of",
		"return",
		"static",
		"super",
		"switch",
		"this",
		"throw",
		"true",
		"try",
		"type",
		"typeof",
		"undefined",
		"var",
		"void",
		"while",
		"yield"
	];

	private static readonly string[] Sh =
	[
		"case",
		"do",
		"done",
		"elif",
		"else",
		"esac",
		"export",
		"fi",
		"for",
		"function",
		"if",
		"in",
		"local",
		"return",
		"then",
		"until",
		"while"
	];

	private static readonly string[] Sql =
	[
		"add",
		"all",
		"alter",
		"and",
		"as",
		"asc",
		"between",
		"by",
		"case",
		"create",
		"delete",
		"desc",
		"distinct",
		"drop",
		"else",
		"end",
		"exists",
		"from",
		"group",
		"having",
		"in",
		"index",
		"inner",
		"insert",
		"into",
		"is",
		"join",
		"left",
		"like",
		"limit",
		"not",
		"null",
		"on",
		"or",
		"order",
		"outer",
		"primary",
		"right",
		"select",
		"set",
		"table",
		"then",
		"union",
		"unique",
		"update",
		"values",
		"view",
		"when",
		"where"
	];

	private static readonly Language CSharp = new(Cs, ["//"], [("/*", "*/")], ['"', '\'']);

	private static readonly Language JavaScript = new(Js, ["//"], [("/*", "*/")], ['"', '\'', '`']);

	private static readonly Language Json = new(["true", "false", "null"], [], [], ['"']);

	private static readonly Language Shell = new(Sh, ["#"], [], ['"', '\'']);

	private static readonly Language Query = new(Sql, ["--"], [("/*", "*/")], ['\''], true);

	private static readonly Language Yaml = new(["true", "false", "null", "yes", "no"], ["#"], [], ['"', '\'']);

	private static readonly Dictionary<string, Language> Known = new(StringComparer.OrdinalIgnoreCase)
	{
		["csharp"] = CSharp,
		["cs"] = CSharp,
		["c#"] = CSharp,
		["javascript"] = JavaScript,
		["js"] = JavaScript,
		["typescript"] = JavaScript,
		["ts"] = JavaScript,
		["jsx"] = JavaScript,
		["tsx"] = JavaScript,
		["json"] = Json,
		["jsonc"] = Json,
		["bash"] = Shell,
		["sh"] = Shell,
		["shell"] = Shell,
		["zsh"] = Shell,
		["sql"] = Query,
		["yaml"] = Yaml,
		["yml"] = Yaml
	};

	public static bool Supports(string? language) => language is not null && Known.ContainsKey(language);

	/// <summary>The code as HTML: escaped, with its comments, strings, numbers and keywords in spans. The text of the result without its tags is the code.</summary>
	public static string Html(string code, string language)
	{
		if (!Known.TryGetValue(language, out var rules))
			return WebUtility.HtmlEncode(code);
		var keywords = new HashSet<string>(rules.Keywords, rules.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		var html = new StringBuilder(code.Length * 2);
		var plain = new StringBuilder();

		void Flush()
		{
			if (plain.Length > 0)
				_ = html.Append(WebUtility.HtmlEncode(plain.ToString()));
			_ = plain.Clear();
		}

		void Token(string kind, string text)
		{
			Flush();
			_ = html.Append("<span class=\"tok-").Append(kind).Append("\">").Append(WebUtility.HtmlEncode(text)).Append("</span>");
		}

		var i = 0;
		while (i < code.Length)
		{
			var c = code[i];
			if (rules.LineComments.FirstOrDefault(p => string.CompareOrdinal(code, i, p, 0, p.Length) == 0) is { } line)
			{
				var end = code.IndexOf('\n', i);
				end = end < 0 ? code.Length : end;
				Token("comment", code[i..end]);
				i = end;
			}
			else if (rules.BlockComments.FirstOrDefault(b => string.CompareOrdinal(code, i, b.Open, 0, b.Open.Length) == 0) is { Open: not null } block)
			{
				var close = code.IndexOf(block.Close, i + block.Open.Length, StringComparison.Ordinal);
				var end = close < 0 ? code.Length : close + block.Close.Length;
				Token("comment", code[i..end]);
				i = end;
			}
			else if (Array.IndexOf(rules.Quotes, c) >= 0)
			{
				var end = i + 1;
				// a string ends at its quote, or at the end of the line for a quote that is never closed (so one stray quote does not colour the page)
				while (end < code.Length && code[end] != c && (code[end] != '\n' || c == '`'))
					end += code[end] == '\\' && end + 1 < code.Length && code[end + 1] != '\n' ? 2 : 1;
				end = end < code.Length && code[end] == c ? end + 1 : Math.Min(end, code.Length);
				Token("string", code[i..end]);
				i = end;
			}
			else if (char.IsAsciiDigit(c) && (i == 0 || !(char.IsAsciiLetterOrDigit(code[i - 1]) || code[i - 1] == '_')))
			{
				var end = i + 1;
				while (end < code.Length && (char.IsAsciiLetterOrDigit(code[end]) || code[end] is '.' or '_'))
					end++;
				Token("number", code[i..end]);
				i = end;
			}
			else if (char.IsLetter(c) || c == '_')
			{
				var end = i + 1;
				while (end < code.Length && (char.IsLetterOrDigit(code[end]) || code[end] == '_'))
					end++;
				var word = code[i..end];
				if (keywords.Contains(word))
					Token("keyword", word);
				else
					_ = plain.Append(word);
				i = end;
			}
			else
			{
				_ = plain.Append(c);
				i++;
			}
		}
		Flush();
		return html.ToString();
	}
}

/// <summary>Markdig's extension that writes a fenced block of a language the highlighter knows through it, and any other block as Markdig does.</summary>
internal sealed class HighlightExtension : IMarkdownExtension
{
	public void Setup(MarkdownPipelineBuilder pipeline)
	{ }

	public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
	{
		if (renderer is HtmlRenderer html && html.ObjectRenderers.FindExact<CodeBlockRenderer>() is { } original)
			html.ObjectRenderers.Replace<CodeBlockRenderer>(new HighlightedCodeBlockRenderer(original));
	}

	private sealed class HighlightedCodeBlockRenderer(CodeBlockRenderer original) : HtmlObjectRenderer<CodeBlock>
	{
		protected override void Write(HtmlRenderer renderer, CodeBlock obj)
		{
			if (obj is FencedCodeBlock { Info: { Length: > 0 } info } && Highlighter.Supports(info))
			{
				_ = renderer.EnsureLine().Write("<pre><code class=\"language-").WriteEscape(info).Write("\">");
				_ = renderer.Write(Highlighter.Html(obj.Lines.ToString(), info));
				_ = renderer.Write("</code></pre>\n");
				return;
			}
			original.Write(renderer, obj);
		}
	}
}
