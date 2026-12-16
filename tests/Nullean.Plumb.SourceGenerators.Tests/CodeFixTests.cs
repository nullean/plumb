using System.Collections.Immutable;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Nullean.Plumb.CodeFixes;

namespace Nullean.Plumb.SourceGenerators.Tests;

public class CodeFixTests
{
	private const string Source =
		"""
		using System.Text.Json.Serialization;

		[JsonSerializable(typeof(Note))]
		internal sealed partial class AppJson : JsonSerializerContext;

		public sealed record Note;
		public sealed record Tag;
		""";

	private static async Task<string> Fix(string types)
	{
		using var workspace = new AdhocWorkspace();
		var project = workspace.AddProject("p", LanguageNames.CSharp).WithMetadataReferences([
			MetadataReference.CreateFromFile(typeof(object).Assembly.Location)
		]);
		var document = workspace.AddDocument(project.Id, "a.cs", SourceText.From(Source));
		var root = (await document.GetSyntaxRootAsync())!;
		var span = root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>().First(c => c.Identifier.Text == "AppJson").Span;
		var properties = ImmutableDictionary<string, string?>.Empty.Add(AddJsonSerializable.Types, types);
		var descriptor = new DiagnosticDescriptor("PLMB005", "t", "m", "c", DiagnosticSeverity.Error, true);
		var diagnostic = Diagnostic.Create(descriptor, Location.Create(root.SyntaxTree, span), properties);

		var actions = new List<CodeAction>();
		var context = new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None);
		await new AddJsonSerializable().RegisterCodeFixesAsync(context);
		var operation = (await actions.Single().GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>().Single();
		var changed = operation.ChangedSolution.GetDocument(document.Id)!;
		return (await changed.GetTextAsync()).ToString();
	}

	[Test]
	public async Task Every_missing_type_is_added_in_one_fix()
	{
		var text = await Fix("Tag|System.Collections.Generic.IReadOnlyList<Tag>");

		text.Should().Contain("[JsonSerializable(typeof(Tag))]").And.Contain("[JsonSerializable(typeof(System.Collections.Generic.IReadOnlyList<Tag>))]");
		text.Should().Contain("[JsonSerializable(typeof(Note))]");
	}

	[Test]
	public async Task A_type_already_listed_is_not_added_again()
	{
		var text = await Fix("Note|Tag");

		text.Split("typeof(Note)").Length.Should().Be(2);
		text.Should().Contain("typeof(Tag)");
	}
}
