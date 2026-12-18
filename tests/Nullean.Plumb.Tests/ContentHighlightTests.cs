using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Content;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>Fenced code, coloured as the page is made.</summary>
public sealed partial class ContentHighlightTests
{
	[GeneratedRegex("<pre><code class=\"language-([^\"]*)\">(.*?)</code></pre>", RegexOptions.Singleline)]
	private static partial Regex Block();

	[GeneratedRegex("<[^>]*>")]
	private static partial Regex Tags();

	private static async Task<(WebApplication App, string Html)> Page(string markdown, Action<ContentOptions>? configure = null)
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson().AddHtml();
		var app = builder.Build();
		_ = app.MapContent("/docs", new MemoryFiles(new Dictionary<string, string> { ["p.md"] = markdown }), configure);
		await app.StartAsync();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/docs/p");
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await app.GetTestClient().SendAsync(request);
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		return (app, await response.Content.ReadAsStringAsync());
	}

	private static string Fence(string language, string code) => $"# T\n\n```{language}\n{code}\n```\n";

	[Test]
	public async Task A_known_language_has_its_comments_strings_numbers_and_keywords_in_spans_and_nothing_else_in_them()
	{
		var (app, html) = await Page(Fence("csharp", "// hi\nvar x = \"a<b\" + 42; /* c */ foo(1.5);"));
		await using var site = app;

		html.Should().Contain("<span class=\"tok-comment\">// hi</span>");
		html.Should().Contain(
			"<span class=\"tok-keyword\">var</span> x = <span class=\"tok-string\">&quot;a&lt;b&quot;</span> + <span class=\"tok-number\">42</span>;"
		);
		html.Should().Contain("<span class=\"tok-comment\">/* c */</span> foo(<span class=\"tok-number\">1.5</span>);");
		html.Should().Contain("class=\"language-csharp\"");
	}

	[Test]
	public async Task A_quote_inside_a_string_does_not_end_it_and_a_quote_never_closed_stops_at_the_line()
	{
		var (app, html) = await Page(Fence("cs", "var s = \"a\\\"b\" + 1;\nvar t = \"open\nvar u = 2;"));
		await using var site = app;

		html.Should().Contain("<span class=\"tok-string\">&quot;a\\&quot;b&quot;</span> + <span class=\"tok-number\">1</span>;");
		html.Should().Contain("<span class=\"tok-string\">&quot;open</span>\n<span class=\"tok-keyword\">var</span> u = <span class=\"tok-number\">2</span>;");
	}

	[Test]
	[Arguments("json", "{\"a\": [1, true, null]}", "tok-string", "tok-keyword")]
	[Arguments("bash", "# note\nif true; then echo 'x'; fi", "tok-comment", "tok-string")]
	[Arguments("sql", "SELECT 1 FROM t WHERE a = 'x' -- why", "tok-keyword", "tok-comment")]
	[Arguments("yaml", "a: true # on\nb: \"x\"", "tok-comment", "tok-string")]
	[Arguments("ts", "const n: number = 3; // three", "tok-keyword", "tok-number")]
	public async Task The_other_languages_are_known_too(string language, string code, string first, string second)
	{
		var (app, html) = await Page(Fence(language, code));
		await using var site = app;

		html.Should().Contain(first).And.Contain(second);
	}

	[Test]
	public async Task A_language_that_is_not_known_a_block_with_none_and_inline_code_are_as_they_were()
	{
		var (app, html) = await Page("# T\n\n```brainfuck\n+[->+<]\n```\n\n```\nvar x = 1;\n```\n\nAnd `var y` inline.\n");
		await using var site = app;

		html.Should().NotContain("tok-");
		html.Should().Contain("var x = 1;").And.Contain("<code>var y</code>");
	}

	[Test]
	public async Task The_option_turns_it_off()
	{
		var (app, html) = await Page(Fence("csharp", "var x = 1;"), o => o.Highlight = false);
		await using var site = app;

		html.Should().NotContain("tok-");
		html.Should().Contain("var x = 1;");
	}

	[Test]
	public async Task Code_cannot_bring_markup_into_the_page_and_the_markdown_is_unchanged()
	{
		var code = "var s = \"</code></pre><script>alert(1)</script>\"; // <img src=x onerror=1>";
		var (app, html) = await Page(Fence("cs", code));
		await using var site = app;

		html.Should().NotContain("<script>alert(1)</script>").And.NotContain("<img src=x");
		html.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
		using var request = new HttpRequestMessage(HttpMethod.Get, "/docs/p.md");
		using var raw = await app.GetTestClient().SendAsync(request);
		(await raw.Content.ReadAsStringAsync()).Should().Contain(code);
	}

	[Test]
	public async Task The_default_stylesheet_colours_the_tokens_for_light_and_dark()
	{
		var (app, html) = await Page(Fence("cs", "var x = 1;"));
		await using var site = app;

		var sheet = Regex.Match(html, "href=\"(/_plumb/styles\\.[0-9a-f]+\\.css)\"").Groups[1].Value;
		var css = await app.GetTestClient().GetStringAsync(sheet);

		foreach (var token in new[] { "comment", "string", "number", "keyword" })
			css.Should().Contain($".tok-{token}");
		css.Should().Contain("light-dark(");
	}

	[Test]
	public async Task Whatever_the_code_is_the_text_of_the_block_is_the_code_and_every_span_is_closed()
	{
		var pieces = new[]
		{
			"var",
			"x",
			" ",
			"\n",
			"\"",
			"'",
			"`",
			"//",
			"/*",
			"*/",
			"#",
			"--",
			"1",
			"2.5",
			"<",
			">",
			"&",
			"\\",
			"{",
			"}",
			"é",
			"日",
			"true",
			"SELECT",
			"$"
		};
		var languages = new[] { "cs", "js", "json", "bash", "sql", "yaml" };

		await Gen.Select(Gen.Int[0, languages.Length - 1], Gen.Int[0, pieces.Length - 1].List[0, 40]).SampleAsync(
			async t =>
			{
				var (language, indexes) = t;
				var code = string.Concat(indexes.Select(i => pieces[i])).Replace("\r", "", StringComparison.Ordinal);
				// a fence ends at a line of three backticks, which is not code: the pieces have none
				var (app, html) = await Page(Fence(languages[language], code));
				await using var site = app;

				var block = Block().Match(html);
				block.Success.Should().BeTrue();
				System.Net.WebUtility.HtmlDecode(Tags().Replace(block.Groups[2].Value, "")).TrimEnd('\n').Should().Be(code.TrimEnd('\n'));
				Regex.Matches(block.Groups[2].Value, "<span ").Count.Should().Be(Regex.Matches(block.Groups[2].Value, "</span>").Count);
			},
			iter: 60
		);
	}
}
