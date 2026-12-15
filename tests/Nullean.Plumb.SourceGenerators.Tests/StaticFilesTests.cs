using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Nullean.Plumb.Assets.SourceGenerators;

namespace Nullean.Plumb.SourceGenerators.Tests;

public class StaticFilesTests
{
	private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Generate(params string[] paths)
	{
		var driver = CSharpGeneratorDriver.Create(
			generators: [new StaticFilesGenerator().AsSourceGenerator()],
			additionalTexts: paths.Select(path => (AdditionalText)new Listed(path)),
			optionsProvider: new Options()
		);
		var result = driver.RunGenerators(CSharpCompilation.Create("App")).GetRunResult();
		return (string.Join("\n", result.GeneratedTrees.Select(t => t.ToString())), result.Diagnostics);
	}

	[Test]
	[Arguments("notes.css", "NotesCss")]
	[Arguments("images/logo-dark.png", "ImagesLogoDarkPng")]
	[Arguments("2fa.svg", "_2faSvg")]
	[Arguments("static", "_Static")]
	public void NamesAMemberAfterThePath(string path, string name) =>
		Generate(path).Generated.Should().Contain($"StaticFile {name} {{ get; }} = new(typeof(Static).Assembly, \"{path}\");");

	[Test]
	public void WritesNothingWithoutFiles() => Generate().Generated.Should().BeEmpty();

	[Test]
	public void TwoPathsWithOneNameAreAnError()
	{
		var (generated, diagnostics) = Generate("a-b.css", "a_b.css");

		diagnostics.Should().ContainSingle(d => d.Id == "PLMB013").Which.GetMessage().Should().Contain("a-b.css").And.Contain("a_b.css");
		generated.Split("ABCss {").Should().HaveCount(2);
	}

	// an additional file that is someone else's, a .cshtml say, carries no PlumbStaticPath
	[Test]
	public void IgnoresOtherAdditionalFiles() => Generate("").Generated.Should().BeEmpty();

	// the path is the metadata the targets set; the text is never read, as an image has none
	private sealed class Listed(string path) : AdditionalText
	{
		public override string Path => "/app/" + path;

		public string Name => path;

		public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
			throw new InvalidOperationException("a static file is not read");
	}

	private sealed class Options : AnalyzerConfigOptionsProvider
	{
		private sealed class Metadata(string path) : AnalyzerConfigOptions
		{
			public override bool TryGetValue(string key, out string value)
			{
				value = key == "build_metadata.AdditionalFiles.PlumbStaticPath" ? path : "";
				return value.Length > 0;
			}
		}

		public override AnalyzerConfigOptions GlobalOptions => new Metadata("");

		public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Metadata("");

		public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Metadata(((Listed)textFile).Name);
	}
}
