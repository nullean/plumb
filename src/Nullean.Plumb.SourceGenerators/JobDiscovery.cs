using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullean.Plumb.SourceGenerators;

/// <summary>One <c>Module&lt;TService&gt;</c> the compilation can see: a module that declares jobs.</summary>
internal sealed class ServiceModuleInfo(INamedTypeSymbol module, INamedTypeSymbol service)
{
	public INamedTypeSymbol Module { get; } = module;
	public INamedTypeSymbol Service { get; } = service;
}

/// <summary>A job a module's Configure declares, as far as its syntax says.</summary>
internal sealed class JobDecl(string name, IReadOnlyList<ITypeSymbol> types, Location location)
{
	public string Name { get; } = name;

	/// <summary>The input, then the status when there is one, then the output: what the typed key carries.</summary>
	public IReadOnlyList<ITypeSymbol> Types { get; } = types;

	public Location Location { get; } = location;

	/// <summary>The name as a property: <c>export-file</c> is <c>ExportFile</c>.</summary>
	public string Property => string.Concat(Name.Split('-').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
}

internal static class JobDiscovery
{
	public static ServiceModuleInfo? AsServiceModule(INamedTypeSymbol type)
	{
		if (type.IsAbstract || type.TypeKind != TypeKind.Class)
			return null;
		for (var b = type.BaseType; b is not null; b = b.BaseType)
		{
			if (
				b.Name == "Module" && b.TypeArguments.Length == 1 && b.ContainingNamespace.ToDisplayString() == "Nullean.Plumb" &&
				b.TypeArguments[0] is INamedTypeSymbol service
			)
				return new ServiceModuleInfo(type, service);
		}
		return null;
	}

	public static List<ServiceModuleInfo> Modules(Compilation compilation) =>
		[
			.. Discovery
				.PlumbAssemblies(compilation)
				.SelectMany(a => Discovery.Types(a.GlobalNamespace))
				.Where(t => compilation.IsSymbolAccessibleWithin(t, compilation.Assembly))
				.Select(AsServiceModule)
				.Where(m => m is not null)
				.Select(m => m!)
				.OrderBy(m => Discovery.Full(m.Module), System.StringComparer.Ordinal)
		];

	/// <summary>
	/// What Configure declares with <c>Schedule</c>, <c>FireAndForget</c> and <c>Background</c>. <paramref name="badName"/> hears of a name that is not a
	/// literal of lower-case words and dashes, <paramref name="duplicate"/> of a name used twice, <paramref name="badCron"/> of a literal cron that cannot be read.
	/// </summary>
	public static List<JobDecl> Jobs(
		Compilation compilation,
		ServiceModuleInfo module,
		System.Action<Location> badName,
		System.Action<Location, string> duplicate,
		System.Action<Location, string> badCron
	)
	{
		var jobs = new List<JobDecl>();
		var seen = new HashSet<string>();
		foreach (var reference in module.Module.GetMembers("Configure").OfType<IMethodSymbol>().SelectMany(m => m.DeclaringSyntaxReferences))
		{
			var body = reference.GetSyntax();
			var model = compilation.GetSemanticModel(body.SyntaxTree);
			var parameter = (body as MethodDeclarationSyntax)?.ParameterList.Parameters.FirstOrDefault()?.Identifier.Text;
			foreach (var call in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
			{
				if (call.Expression is not MemberAccessExpressionSyntax access || access.Expression.ToString() != parameter)
					continue;
				var member = access.Name.Identifier.Text;
				if (member is not ("Schedule" or "FireAndForget" or "Background"))
					continue;
				if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
					continue;
				var argument = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
				var name = argument is null ? null : model.GetConstantValue(argument).Value as string;
				if (
					name is null || name.Length == 0 || !name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') ||
					!char.IsLetter(name[0]) || name.EndsWith("-", System.StringComparison.Ordinal) || name.Contains("--")
				)
				{
					badName(call.GetLocation());
					continue;
				}
				if (!seen.Add(name))
				{
					duplicate(call.GetLocation(), name);
					continue;
				}
				if (member == "Schedule" && call.ArgumentList.Arguments.Count > 1)
					CheckCron(model, call.ArgumentList.Arguments[1].Expression, badCron);
				jobs.Add(new JobDecl(name, [.. method.TypeArguments], call.GetLocation()));
			}
		}
		return jobs;
	}

	// a cron written as a literal is checked here: either as text, or as the argument of CronExpression.Parse
	private static void CheckCron(SemanticModel model, ExpressionSyntax expression, System.Action<Location, string> badCron)
	{
		if (
			expression is InvocationExpressionSyntax
			{
				Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Parse" or "TryParse" } parse
			} call && model.GetTypeInfo(parse.Expression).Type?.Name == "CronExpression" && call.ArgumentList.Arguments.Count > 0
		)
			expression = call.ArgumentList.Arguments[0].Expression;
		if (model.GetConstantValue(expression).Value is string text && !CronSyntax.TryRead(text, out _, out var error))
			badCron(expression.GetLocation(), error ?? "");
	}

	/// <summary>A file name for the keys of a module that no other module's can have.</summary>
	public static string HintName(ServiceModuleInfo module) => string.Concat(module.Module.ToDisplayString().Select(c => char.IsLetterOrDigit(c) ? c : '_'));

	/// <summary>The class that holds the typed keys of a module, written next to it.</summary>
	public static string KeysName(ServiceModuleInfo module) => module.Module.Name + "Keys";

	public static string Keys(ServiceModuleInfo module, List<JobDecl> jobs)
	{
		var text = new System.Text.StringBuilder();
		var space = module.Module.ContainingNamespace;
		var named = !space.IsGlobalNamespace;
		if (named)
			text.AppendLine($"namespace {space.ToDisplayString()}\n{{");
		text.AppendLine(
			"\t/// <summary>The typed keys of the jobs <see cref=\"" + XmlName(module.Module) + "\"/> declares: what <c>IJobs.Start</c> takes.</summary>"
		);
		text.AppendLine($"\tinternal static class {KeysName(module)}");
		text.AppendLine("\t{");
		foreach (var job in jobs)
		{
			var type = job.Types.Count == 0
				? "global::Nullean.Plumb.JobKey"
				: $"global::Nullean.Plumb.JobKey<{string.Join(", ", job.Types.Select(Discovery.Full))}>";
			text.AppendLine($"\t\t/// <summary>The job <c>{job.Name}</c>.</summary>");
			text.AppendLine($"\t\tpublic static {type} {job.Property} {{ get; }} = new(typeof({Discovery.Full(module.Module)}), \"{job.Name}\");");
		}
		text.AppendLine("\t}");
		if (named)
			text.AppendLine("}");
		return text.ToString();
	}

	private static string XmlName(INamedTypeSymbol type) => Discovery.Full(type).Replace("global::", "").Replace("<", "{").Replace(">", "}");
}
