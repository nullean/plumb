using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullean.Plumb.CodeFixes;

/// <summary>
/// PLMB005 names a type no <c>[JsonSerializable]</c> lists. The diagnostic carries every type missing from that context, and this adds
/// them all in one edit, so a module is not fixed one type at a time.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddJsonSerializable)), Shared]
public sealed class AddJsonSerializable : CodeFixProvider
{
	/// <summary>The property of the diagnostic that holds the missing types, as C# type names joined by <c>|</c>.</summary>
	public const string Types = "types";

	public override ImmutableArray<string> FixableDiagnosticIds => ["PLMB005"];

	public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

	public override async Task RegisterCodeFixesAsync(CodeFixContext context)
	{
		var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
		foreach (var diagnostic in context.Diagnostics)
		{
			if (!diagnostic.Properties.TryGetValue(Types, out var types) || string.IsNullOrEmpty(types))
				continue;
			if (root?.FindNode(diagnostic.Location.SourceSpan).AncestorsAndSelf().OfType<ClassDeclarationSyntax>().FirstOrDefault() is not { } declaration)
				continue;
			var names = types!.Split('|');
			context.RegisterCodeFix(
				CodeAction.Create(
					names.Length == 1 ? $"Add [JsonSerializable(typeof({names[0]}))]" : $"Add {names.Length} missing [JsonSerializable] types",
					_ => Add(context.Document, root, declaration, names),
					equivalenceKey: nameof(AddJsonSerializable)
				),
				diagnostic
			);
		}
	}

	private static Task<Document> Add(Document document, SyntaxNode root, ClassDeclarationSyntax declaration, string[] names)
	{
		var present = declaration
			.AttributeLists
			.SelectMany(l => l.Attributes)
			.Where(a => a.Name.ToString().StartsWith("JsonSerializable", System.StringComparison.Ordinal))
			.Select(a => a.ArgumentList?.Arguments.FirstOrDefault()?.Expression.ToString())
			.ToList();
		var lists = names
			.Where(n => !present.Contains($"typeof({n})"))
			.Select(
				n => SyntaxFactory.AttributeList(
					SyntaxFactory.SingletonSeparatedList(
						SyntaxFactory.Attribute(
							SyntaxFactory.ParseName("JsonSerializable"),
							SyntaxFactory.AttributeArgumentList(
								SyntaxFactory.SingletonSeparatedList(SyntaxFactory.AttributeArgument(SyntaxFactory.ParseExpression($"typeof({n})")))
							)
						)
					)
				).WithAdditionalAnnotations(Microsoft.CodeAnalysis.Formatting.Formatter.Annotation)
			)
			.ToArray();
		var updated = declaration.WithAttributeLists(declaration.AttributeLists.AddRange(lists));
		return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(declaration, updated)));
	}
}
