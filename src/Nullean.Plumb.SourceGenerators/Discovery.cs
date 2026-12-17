using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullean.Plumb.SourceGenerators;

/// <summary>One <c>Module&lt;T, TId, TService&gt;</c> the compilation can see.</summary>
internal sealed class ModuleInfo(INamedTypeSymbol module, INamedTypeSymbol entity, ITypeSymbol id, INamedTypeSymbol service)
{
	public INamedTypeSymbol Module { get; } = module;
	public INamedTypeSymbol Entity { get; } = entity;
	public ITypeSymbol Id { get; } = id;
	public INamedTypeSymbol Service { get; } = service;
}

internal sealed class Act(string name, bool collection, ITypeSymbol? input)
{
	public string Name { get; } = name;
	public bool Collection { get; } = collection;
	public ITypeSymbol? Input { get; } = input;
}

// shared with the Html generator, which compiles this file too
internal static class Discovery
{
	public static string Full(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

	public static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol space)
	{
		foreach (var member in space.GetMembers())
		{
			if (member is INamespaceSymbol inner)
			{
				foreach (var type in Types(inner))
					yield return type;
			}
			else if (member is INamedTypeSymbol named)
			{
				yield return named;
				foreach (var nested in named.GetTypeMembers())
					yield return nested;
			}
		}
	}

	/// <summary>This assembly, and every referenced one that itself references Nullean.Plumb.</summary>
	public static IEnumerable<IAssemblySymbol> PlumbAssemblies(Compilation compilation) =>
		new[] { compilation.Assembly }.Concat(
			compilation
				.SourceModule
				.ReferencedAssemblySymbols
				.Where(
					a => !a.Name.StartsWith("Nullean.Plumb", System.StringComparison.Ordinal) && a.Modules.Any(
						m => m.ReferencedAssemblies.Any(r => r.Name == "Nullean.Plumb")
					)
				)
		);

	public static ModuleInfo? AsModule(INamedTypeSymbol type)
	{
		if (type.IsAbstract || type.TypeKind != TypeKind.Class)
			return null;
		for (var b = type.BaseType; b is not null; b = b.BaseType)
		{
			if (
				b.Name == "Module" && b.TypeArguments.Length == 3 && b.ContainingNamespace.ToDisplayString() == "Nullean.Plumb" &&
				b.TypeArguments[0] is INamedTypeSymbol entity && b.TypeArguments[2] is INamedTypeSymbol service
			)
				return new ModuleInfo(type, entity, b.TypeArguments[1], service);
		}
		return null;
	}

	public static List<ModuleInfo> Modules(Compilation compilation) =>
		[
			.. PlumbAssemblies(compilation)
				.SelectMany(a => Types(a.GlobalNamespace))
				.Where(t => compilation.IsSymbolAccessibleWithin(t, compilation.Assembly))
				.Select(AsModule)
				.Where(m => m is not null)
				.Select(m => m!)
				.OrderBy(m => Full(m.Module), System.StringComparer.Ordinal)
		];

	// kept in step with ModuleNames.Kebab in the runtime
	public static string Kebab(string text)
	{
		var kebab = new StringBuilder();
		for (var i = 0; i < text.Length; i++)
		{
			if (char.IsUpper(text[i]) && i > 0)
				kebab.Append('-');
			kebab.Append(char.ToLowerInvariant(text[i]));
		}
		return kebab.ToString();
	}

	// an action of a state machine is named after its trigger: an enum member or a literal
	private static string? TriggerName(SemanticModel model, ExpressionSyntax argument)
	{
		var trigger = model.GetSymbolInfo(argument).Symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } member
			? member.Name
			: model.GetConstantValue(argument).Value as string;
		return trigger is null ? null : string.Join("-", trigger.Split(['_'], System.StringSplitOptions.RemoveEmptyEntries).Select(Kebab));
	}

	// kept in step with ModuleNames in the runtime
	private static readonly Dictionary<string, string> Irregular = new()
	{
		["person"] = "people",
		["man"] = "men",
		["woman"] = "women",
		["child"] = "children",
		["foot"] = "feet",
		["tooth"] = "teeth",
		["mouse"] = "mice",
		["goose"] = "geese",
		["ox"] = "oxen",
		["datum"] = "data",
		["criterion"] = "criteria",
		["analysis"] = "analyses",
		["index"] = "indices",
		["matrix"] = "matrices",
		["vertex"] = "vertices",
		["axis"] = "axes",
		["leaf"] = "leaves",
		["life"] = "lives",
		["knife"] = "knives",
		["half"] = "halves",
		["wolf"] = "wolves",
		["series"] = "series",
		["species"] = "species",
		["sheep"] = "sheep",
		["fish"] = "fish",
		["news"] = "news",
		["equipment"] = "equipment",
		["information"] = "information",
		["deer"] = "deer"
	};

	public static string Pattern(string entity)
	{
		var name = Kebab(entity);
		var cut = name.LastIndexOf('-') + 1;
		if (Irregular.TryGetValue(name.Substring(cut), out var irregular))
			return "/" + name.Substring(0, cut) + irregular;
		if (name.Length > 1 && name.EndsWith("y", System.StringComparison.Ordinal) && "aeiou".IndexOf(name[name.Length - 2]) < 0)
			return "/" + name.Substring(0, name.Length - 1) + "ies";
		var es = new[] { "s", "x", "ch", "sh" }.Any(s => name.EndsWith(s, System.StringComparison.Ordinal));
		return "/" + name + (es ? "es" : "s");
	}

	/// <summary>The id of a resource there is one of: <c>Nullean.Plumb.Singleton</c>.</summary>
	public static bool IsSingleton(ITypeSymbol type) => type.Name == "Singleton" && type.ContainingNamespace.ToDisplayString() == "Nullean.Plumb";

	public static bool IsParsable(ITypeSymbol type) =>
		type.AllInterfaces.Any(
			i => i.Name == "IParsable" && i.ContainingNamespace.ToDisplayString() == "System" && i.TypeArguments.Length ==
				1 && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type)
		);

	/// <summary>One value of a composite key: a constructor parameter, and the property that holds it.</summary>
	public sealed class KeyPart(string name, string property, ITypeSymbol type)
	{
		public string Name { get; } = name;
		public string Property { get; } = property;
		public ITypeSymbol Type { get; } = type;
	}

	/// <summary>The values of a record that is a key; null when it is not one.</summary>
	public static List<KeyPart>? KeyParts(ITypeSymbol type)
	{
		if (type is not INamedTypeSymbol { IsRecord: true, IsAbstract: false } record)
			return null;
		var constructors = record
			.InstanceConstructors
			.Where(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length > 0)
			.Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, record)))
			.ToList();
		if (constructors.Count != 1)
			return null;
		var parts = new List<KeyPart>();
		foreach (var parameter in constructors[0].Parameters)
		{
			var property = record
				.GetMembers()
				.OfType<IPropertySymbol>()
				.FirstOrDefault(p => string.Equals(p.Name, parameter.Name, System.StringComparison.OrdinalIgnoreCase));
			if (property is null || !IsParsable(parameter.Type))
				return null;
			parts.Add(new KeyPart(parameter.Name, property.Name, parameter.Type));
		}
		return parts;
	}

	public static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name.Substring(1);

	/// <summary>The <c>Pattern</c> a module overrides, when it is a constant the typed routes can be written from.</summary>
	public static string? DeclaredPattern(Compilation compilation, ModuleInfo module)
	{
		var attribute = module
			.Module
			.GetAttributes()
			.FirstOrDefault(a => a.AttributeClass?.Name == "ModuleAttribute" && a.AttributeClass.ContainingNamespace.ToDisplayString() == "Nullean.Plumb");
		if (attribute?.ConstructorArguments.FirstOrDefault().Value is string declared)
			return declared;
		for (var type = module.Module; type is not null; type = type.BaseType)
		{
			var property = type.GetMembers("Pattern").OfType<IPropertySymbol>().FirstOrDefault(p => p.IsOverride);
			if (property is null)
				continue;
			foreach (var reference in property.DeclaringSyntaxReferences)
			{
				if (reference.GetSyntax() is not PropertyDeclarationSyntax { ExpressionBody.Expression: { } expression })
					continue;
				return compilation.GetSemanticModel(expression.SyntaxTree).GetConstantValue(expression).Value as string;
			}
			return null;
		}
		return null;
	}

	/// <summary>The names of the parameters of a route pattern.</summary>
	public static List<string> Parameters(string pattern) =>
		[
			.. System
				.Text
				.RegularExpressions
				.Regex
				.Matches(pattern, @"\{\*{0,2}([^{}:=?*]+)")
				.Cast<System.Text.RegularExpressions.Match>()
				.Select(m => m.Groups[1].Value)
		];

	public static string Escape(string name) =>
		Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) == Microsoft.CodeAnalysis.CSharp.SyntaxKind.None ? name : "@" + name;

	public static IEnumerable<IPropertySymbol> PublicProperties(INamedTypeSymbol type)
	{
		for (var t = type; t is not null; t = t.BaseType)
		{
			foreach (var property in t.GetMembers().OfType<IPropertySymbol>())
			{
				if (!property.IsStatic && property.DeclaredAccessibility == Accessibility.Public && property.Name != "EqualityContract")
					yield return property;
			}
		}
	}

	/// <summary>An enum marked <c>[Flags]</c>, which takes several of its members at once.</summary>
	public static bool IsFlags(ITypeSymbol type) => type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");

	/// <summary>
	/// The members of a <c>[Flags]</c> enum that stand for one flag each: not the zero member, not a combination, and one name for a value two
	/// names share.
	/// </summary>
	public static List<string> SingleFlags(ITypeSymbol type)
	{
		var seen = new HashSet<object>();
		var names = new List<string>();
		foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue))
		{
			var bits = field.ConstantValue is ulong whole ? whole : unchecked((ulong)System.Convert.ToInt64(field.ConstantValue));
			if (bits != 0 && (bits & (bits - 1)) == 0 && seen.Add(bits))
				names.Add(field.Name);
		}
		return names;
	}

	/// <summary>What <c>[AllowedValues("a", "b")]</c> on a property lists; null when it has none.</summary>
	public static List<string>? AllowedValues(IPropertySymbol property)
	{
		var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == "AllowedValuesAttribute");
		if (attribute is null || attribute.ConstructorArguments.Length != 1)
			return null;
		var argument = attribute.ConstructorArguments[0];
		var values = new List<string?>();
		if (argument.Kind == TypedConstantKind.Array)
			values.AddRange(argument.Values.Select(v => v.Value as string));
		else
			values.Add(argument.Value as string);
		return values.Count > 0 && values.All(v => !string.IsNullOrEmpty(v)) ? [.. values.Select(v => v!).Distinct()] : null;
	}

	private static readonly HashSet<string> Lists =
	[
		"System.Collections.Generic.List<T>",
		"System.Collections.Generic.IList<T>",
		"System.Collections.Generic.IReadOnlyList<T>",
		"System.Collections.Generic.ICollection<T>",
		"System.Collections.Generic.IReadOnlyCollection<T>",
		"System.Collections.Generic.IEnumerable<T>",
		"System.Collections.Immutable.ImmutableArray<T>",
		"System.Collections.Immutable.ImmutableList<T>"
	];

	/// <summary>An array or a list of strings.</summary>
	public static bool IsStrings(ITypeSymbol type) => type switch
	{
		IArrayTypeSymbol { Rank: 1 } array => array.ElementType.SpecialType == SpecialType.System_String,
		INamedTypeSymbol { TypeArguments.Length: 1 } named =>
			named.TypeArguments[0].SpecialType == SpecialType.System_String && Lists.Contains(named.OriginalDefinition.ToDisplayString()),
		_ => false
	};

	/// <summary>The properties of a query record a query string fills.</summary>
	public static IEnumerable<IPropertySymbol> QueryProperties(INamedTypeSymbol query) =>
		PublicProperties(query).Where(p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public });

	/// <summary>The action a state machine's <c>Action(trigger)</c> declares; null for any other call.</summary>
	public static string? TriggerOf(Compilation compilation, InvocationExpressionSyntax call)
	{
		if (call is not { Expression: MemberAccessExpressionSyntax access, ArgumentList.Arguments: { Count: 1 } arguments })
			return null;
		var model = compilation.GetSemanticModel(call.SyntaxTree);
		return model.GetTypeInfo(access.Expression).Type?.Name == "MachineActions" ? TriggerName(model, arguments[0].Expression) : null;
	}

	/// <summary>The records a module reads its query string into: every <c>Query&lt;T&gt;()</c> in Configure.</summary>
	public static List<INamedTypeSymbol> Queries(Compilation compilation, ModuleInfo module) =>
		[
			.. module
				.Module
				.GetMembers("Configure")
				.OfType<IMethodSymbol>()
				.SelectMany(m => m.DeclaringSyntaxReferences)
				.SelectMany(reference =>
				{
					var body = reference.GetSyntax();
					var model = compilation.GetSemanticModel(body.SyntaxTree);
					return body
						.DescendantNodes()
						.OfType<MemberAccessExpressionSyntax>()
						.Select(a => a.Name)
						.OfType<GenericNameSyntax>()
						.Where(n => n.Identifier.Text == "Query" && n.TypeArgumentList.Arguments.Count == 1)
						.Select(n => model.GetTypeInfo(n.TypeArgumentList.Arguments[0]).Type as INamedTypeSymbol);
				})
				.OfType<INamedTypeSymbol>()
		];

	// the call that gives an operation its body, when the chain from this access reaches one: f.Show.Authorize(..).Use(..)
	private static SyntaxNode? ChainUses(MemberAccessExpressionSyntax access)
	{
		SyntaxNode node = access;
		while (node.Parent is MemberAccessExpressionSyntax next && next.Expression == node)
		{
			if (next.Parent is InvocationExpressionSyntax call && next.Name.Identifier.Text.StartsWith("Use", System.StringComparison.Ordinal))
				return call;
			node = next.Parent is InvocationExpressionSyntax inv ? inv : next;
		}
		return null;
	}

	// what Configure declares, read from its syntax: the operations it mentions and the actions it names
	public static (List<Act> Actions, HashSet<string> Declared) Declarations(
		Compilation compilation,
		ModuleInfo module,
		System.Action<Location>? badName,
		System.Action<Location, string>? duplicate = null
	)
	{
		var actions = new List<Act>();
		var seen = new HashSet<string>();
		var bodies = new HashSet<string>();
		var declared = new HashSet<string>();
		var configure = module.Module.GetMembers("Configure").OfType<IMethodSymbol>().SelectMany(m => m.DeclaringSyntaxReferences);
		foreach (var reference in configure)
		{
			var body = reference.GetSyntax();
			var model = compilation.GetSemanticModel(body.SyntaxTree);
			var parameter = (body as MethodDeclarationSyntax)?.ParameterList.Parameters.FirstOrDefault()?.Identifier.Text;
			foreach (var access in body.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
			{
				var member = access.Name.Identifier.Text;
				if (member is "Update" or "Show" or "Events")
					declared.Add(member);
				// an operation given a body twice: the second silently replaces or is ignored
				if (
					duplicate is not null &&
					member is "List" or "Show" or "Create" or "Update" or "Patch" or "Delete" or "Events" && access.Expression.ToString() == parameter &&
					ChainUses(access) is { } use && !bodies.Add(member)
				)
					duplicate(use.GetLocation(), member);
				// Upload and Download are common names: only the builder's own count
				if (
					member is not ("Action" or "CollectionAction" or "Upload" or "Download") || access.Parent is not InvocationExpressionSyntax invocation ||
					(member is "Upload" or "Download" && access.Expression.ToString() != parameter)
				)
					continue;
				var argument = invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression;
				var name = argument is null
					? null
					: model.GetTypeInfo(access.Expression).Type?.Name == "MachineActions"
						? TriggerName(model, argument)
						: model.GetConstantValue(argument).Value as string;
				if (name is null || name.Length == 0 || !name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') || !char.IsLetter(name[0]))
				{
					badName?.Invoke(invocation.GetLocation());
					continue;
				}
				// item actions and uploads share POST /{id}/{name}; collection actions and downloads have routes of their own
				var kind = member == "CollectionAction" ? "collection" : member == "Download" ? "download" : "item";
				if (duplicate is not null && !seen.Add(kind + ":" + name))
					duplicate(invocation.GetLocation(), name);
				var input = access.Name is GenericNameSyntax generic ? model.GetTypeInfo(generic.TypeArgumentList.Arguments[0]).Type : null;
				actions.Add(new Act(name, member == "CollectionAction", input));
			}
		}
		return (actions, declared);
	}
}
