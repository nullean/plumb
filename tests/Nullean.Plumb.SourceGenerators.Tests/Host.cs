using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Nullean.Plumb.Html.SourceGenerators;

namespace Nullean.Plumb.SourceGenerators.Tests;

/// <summary>What a run produced: the generators' own diagnostics, what they wrote, and whether the result compiles.</summary>
public sealed record Run(IReadOnlyList<Diagnostic> Diagnostics, string Generated, IReadOnlyList<Diagnostic> Errors)
{
	public IReadOnlyList<string> Ids => [.. Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal)];
}

public static class Host
{
	private static readonly ImmutableArray<MetadataReference> References =
	[
		.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
			.Split(Path.PathSeparator)
			.Where(path => !Path.GetFileName(path).Contains("SourceGenerators", StringComparison.Ordinal))
			.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
	];

	private const string Usings = """
		using System;
		using System.Collections.Generic;
		using Nullean.Plumb;
		""";

	private static CSharpCompilation Compile(string assembly, string source, params MetadataReference[] extra) =>
		CSharpCompilation.Create(
			assembly,
			[CSharpSyntaxTree.ParseText(Usings + "\n" + source, path: $"/app/{assembly}.cs")],
			[.. References, .. extra],
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
		);

	/// <summary>A library of modules, as a split app has one.</summary>
	public static MetadataReference Library(string source, string name = "Lib")
	{
		using var stream = new MemoryStream();
		var emitted = Run(Compile(name, source), [], out var output).Errors.Count == 0 ? output.Emit(stream) : null;
		return emitted is { Success: true }
			? MetadataReference.CreateFromImage(stream.ToArray())
			: throw new InvalidOperationException(string.Join("\n", output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)));
	}

	public static Run Generate(string source, string[]? cshtml = null, params MetadataReference[] extra) =>
		Run(Compile("App", source, extra), cshtml ?? [], out _);

	private static Run Run(CSharpCompilation compilation, string[] cshtml, out Compilation output)
	{
		var driver = CSharpGeneratorDriver.Create(
			generators: [new PlumbGenerator().AsSourceGenerator(), new PlumbHtmlGenerator().AsSourceGenerator()],
			additionalTexts: cshtml.Select(path => (AdditionalText)new Text(path)),
			optionsProvider: new Options()
		);
		var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out var diagnostics).GetRunResult();
		var generated = string.Join("\n", result.GeneratedTrees.Select(t => t.ToString()));
		// the classes RazorSlices would generate for the .cshtml files are not here
		var errors = output
			.GetDiagnostics()
			.Where(d => d.Severity == DiagnosticSeverity.Error && !(cshtml.Length > 0 && d.Id is "CS0234" or "CS0400"))
			.ToList();
		return new Run(diagnostics, generated, errors);
	}

	private sealed class Text(string path) : AdditionalText
	{
		public override string Path => path;

		public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From("");
	}

	private sealed class Options : AnalyzerConfigOptionsProvider
	{
		private sealed class Global : AnalyzerConfigOptions
		{
			public override bool TryGetValue(string key, out string value)
			{
				value = key switch
				{
					"build_property.projectdir" => "/app/",
					"build_property.rootnamespace" => "App",
					_ => ""
				};
				return value.Length > 0;
			}
		}

		public override AnalyzerConfigOptions GlobalOptions { get; } = new Global();

		public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

		public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
	}
}
