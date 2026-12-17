using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Nullean.Plumb.SourceGenerators;

[Generator]
public sealed class PlumbGenerator : IIncrementalGenerator
{
	public static readonly DiagnosticDescriptor EntityShape = Error(
		"PLMB001",
		"A module's entity must be a record with an Id",
		"'{0}' cannot be a module entity: it must be a record with a property 'Id' of type '{1}' that can be set in a 'with' expression"
	);

	public static readonly DiagnosticDescriptor UpdateWithoutShow = Error(
		"PLMB002",
		"Update needs Show",
		"'{0}' declares Update without Show: an update starts from the stored value"
	);

	public static readonly DiagnosticDescriptor ActionName = Error(
		"PLMB004",
		"An action name must be a literal",
		"The name of an action must be a string literal of lower-case words and dashes, so its typed route can be written"
	);

	public static readonly DiagnosticDescriptor MissingJson = Error(
		"PLMB005",
		"Type missing from the JSON context",
		"'{0}' is not in any [JsonSerializable] of this project: the routes of '{1}' cannot serialise it"
	);

	public static readonly DiagnosticDescriptor DuplicateRoutes = Error(
		"PLMB006",
		"Two modules over one entity name",
		"'{0}' and '{1}' are both modules over an entity named '{2}': their typed routes would have the same name"
	);

	public static readonly DiagnosticDescriptor QueryShape = Error(
		"PLMB008",
		"A query record must be constructible",
		"'{0}' cannot be read from a query string: it must be a record with a public parameterless constructor and no 'required' members"
	);

	public static readonly DiagnosticDescriptor QueryProperty = Warning(
		"PLMB009",
		"A property a query string cannot fill",
		"'{0}.{1}' is a '{2}', which a query string cannot fill: it keeps its default"
	);

	public static readonly DiagnosticDescriptor KeyShape = Error(
		"PLMB010",
		"A key that routes cannot carry",
		"'{0}' cannot be the id of a module: it must be IParsable, or a record whose constructor takes only IParsable values it has properties for"
	);

	public static readonly DiagnosticDescriptor DuplicateAction = Error(
		"PLMB015",
		"An action declared twice",
		"'{0}' is declared twice in this module: both would answer the same route"
	);

	public static readonly DiagnosticDescriptor DuplicateOperation = Error(
		"PLMB016",
		"An operation given a body twice",
		"'{0}' is given a body twice in this module: the second would replace the first, or never run"
	);

	public static readonly DiagnosticDescriptor AmbiguousService = Warning(
		"PLMB017",
		"No single implementation to register",
		"'{0}' has {1} implementations in this project, so AddModules() does not register it: register one yourself, or mark '{0}' [PlumbService(PlumbLifetime.External)]"
	);

	public static readonly DiagnosticDescriptor StatefulScoped = Warning(
		"PLMB018",
		"A scoped service that keeps state",
		"'{0}' is registered as scoped but keeps '{1}', which is lost with every request: mark it [PlumbService(PlumbLifetime.Singleton)], or [PlumbService(PlumbLifetime.Scoped)] if that is meant"
	);

	public static readonly DiagnosticDescriptor JobName = Error(
		"PLMB023",
		"A job name must be a literal",
		"The name of a job must be a string literal of lower-case words and dashes, so its typed key can be written"
	);

	public static readonly DiagnosticDescriptor DuplicateJob = Error(
		"PLMB024",
		"A job declared twice",
		"'{0}' is declared twice in this module: a job's name is its identity, so the second would replace the first"
	);

	public static readonly DiagnosticDescriptor CronLiteral = Error("PLMB025", "A cron expression that cannot be read", "{0}");

	private static DiagnosticDescriptor Error(string id, string title, string message) =>
		new(id, title, message, "Nullean.Plumb", DiagnosticSeverity.Error, isEnabledByDefault: true);

	private static DiagnosticDescriptor Warning(string id, string title, string message) =>
		new(id, title, message, "Nullean.Plumb", DiagnosticSeverity.Warning, isEnabledByDefault: true);

	public void Initialize(IncrementalGeneratorInitializationContext context) => context.RegisterSourceOutput(context.CompilationProvider, Generate);

	private static void Generate(SourceProductionContext spc, Compilation compilation)
	{
		if (compilation.GetTypeByMetadataName("Nullean.Plumb.Module`3") is null)
			return;

		var modules = new List<ModuleInfo>();
		foreach (var module in Discovery.Modules(compilation))
		{
			if (!IsValidEntity(module))
				spc.ReportDiagnostic(Diagnostic.Create(EntityShape, Where(module.Module), module.Entity.Name, module.Id.Name));
			else if (!Discovery.IsSingleton(module.Id) && !Discovery.IsParsable(module.Id) && Discovery.KeyParts(module.Id) is null)
				spc.ReportDiagnostic(Diagnostic.Create(KeyShape, Where(module.Module), module.Id.ToDisplayString()));
			else
				modules.Add(module);
		}

		var serviceModules = JobDiscovery.Modules(compilation);
		var jobTypes = new List<(ITypeSymbol Type, string Module)>();
		foreach (var module in serviceModules.Where(m => SymbolEqualityComparer.Default.Equals(m.Module.ContainingAssembly, compilation.Assembly)))
		{
			var jobs = JobDiscovery.Jobs(
				compilation,
				module,
				at => spc.ReportDiagnostic(Diagnostic.Create(JobName, at)),
				(at, name) => spc.ReportDiagnostic(Diagnostic.Create(DuplicateJob, at, name)),
				(at, error) => spc.ReportDiagnostic(Diagnostic.Create(CronLiteral, at, error))
			);
			if (jobs.Count > 0)
				Add(spc, "PlumbJobKeys." + JobDiscovery.HintName(module) + ".g.cs", JobDiscovery.Keys(module, jobs));
			jobTypes.AddRange(jobs.SelectMany(j => j.Types).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).Select(t => (t, module.Module.Name)));
		}

		var routes = new StringBuilder();
		var attributes = new StringBuilder();
		var inputs = new List<ITypeSymbol>();
		var named = new Dictionary<string, ModuleInfo>();
		foreach (var module in modules.Where(m => SymbolEqualityComparer.Default.Equals(m.Module.ContainingAssembly, compilation.Assembly)))
		{
			var (actions, declared) = Discovery.Declarations(
				compilation,
				module,
				d => spc.ReportDiagnostic(Diagnostic.Create(ActionName, d)),
				(at, name) => spc.ReportDiagnostic(Diagnostic.Create(char.IsUpper(name[0]) ? DuplicateOperation : DuplicateAction, at, name))
			);
			if (declared.Contains("Update") && !declared.Contains("Show"))
				spc.ReportDiagnostic(Diagnostic.Create(UpdateWithoutShow, Where(module.Module), module.Module.Name));
			foreach (var input in actions.Select(a => a.Input).Where(i => i is not null))
				attributes.AppendLine(
					$"[assembly: global::Nullean.Plumb.ActionInputAttribute(typeof({Discovery.Full(module.Module)}), typeof({Discovery.Full(input!)}))]"
				);

			foreach (var query in Discovery.Queries(compilation, module))
				attributes.AppendLine(
					$"[assembly: global::Nullean.Plumb.QueryInputAttribute(typeof({Discovery.Full(module.Module)}), typeof({Discovery.Full(query)}))]"
				);

			if (named.TryGetValue(module.Entity.Name, out var other))
			{
				spc.ReportDiagnostic(Diagnostic.Create(DuplicateRoutes, Where(module.Module), other.Module.Name, module.Module.Name, module.Entity.Name));
				continue;
			}
			named.Add(module.Entity.Name, module);
			Routes(compilation, routes, module, actions, declared.Contains("Events"));
		}

		if (routes.Length > 0 || attributes.Length > 0)
			Add(spc, "PlumbRoutes.g.cs", attributes.ToString() + routes);

		// action inputs declared here or by a referenced module, for their constraints
		foreach (var assembly in Discovery.PlumbAssemblies(compilation))
		{
			inputs.AddRange(
				assembly
					.GetAttributes()
					.Where(a => a.AttributeClass?.Name == "ActionInputAttribute")
					.Select(a => a.ConstructorArguments[1].Value)
					.OfType<ITypeSymbol>()
			);
		}
		foreach (var module in modules.Where(m => SymbolEqualityComparer.Default.Equals(m.Module.ContainingAssembly, compilation.Assembly)))
			inputs.AddRange(Discovery.Declarations(compilation, module, null).Actions.Select(a => a.Input).Where(i => i is not null)!);

		var queries = new List<INamedTypeSymbol>();
		foreach (var assembly in Discovery.PlumbAssemblies(compilation))
		{
			queries.AddRange(
				assembly
					.GetAttributes()
					.Where(a => a.AttributeClass?.Name == "QueryInputAttribute")
					.Select(a => a.ConstructorArguments[1].Value)
					.OfType<INamedTypeSymbol>()
			);
		}
		foreach (var module in modules.Where(m => SymbolEqualityComparer.Default.Equals(m.Module.ContainingAssembly, compilation.Assembly)))
			queries.AddRange(Discovery.Queries(compilation, module));
		var binders = new List<string>();
		foreach (var query in queries.Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
		{
			if (Binder(spc, query) is { } binder)
				binders.Add(binder);
		}

		inputs.AddRange(queries);
		Registrations(spc, compilation, modules, serviceModules, inputs, binders);
		JsonTypes(spc, compilation, modules, jobTypes);
	}

	private static void Add(SourceProductionContext spc, string name, string body) =>
		spc.AddSource(name, SourceText.From("// <auto-generated />\n#nullable enable\n" + body, Encoding.UTF8));

	private static Location? Where(ISymbol symbol) => symbol.Locations.FirstOrDefault(l => l.IsInSource);

	// how the runtime reads and writes a key: one value, or one for each constructor parameter of a record
	private static string RouteKey(ITypeSymbol type)
	{
		var id = Discovery.Full(type);
		if (Discovery.IsParsable(type))
			return $"global::Nullean.Plumb.RouteKey.Of<{id}>()";
		var parts = Discovery.KeyParts(type);
		var names = string.Join(", ", parts.Select(p => $"\"{Discovery.Camel(p.Name)}\""));
		var reads = string.Join(" && ", parts.Select((p, i) => $"global::Nullean.Plumb.RouteKey.Part<{Discovery.Full(p.Type)}>(values[{i}], out var part{i})"));
		var values = string.Join(", ", parts.Select((_, i) => $"part{i}"));
		var writes = string.Join(
			", ",
			parts.Select(p => $"global::System.Convert.ToString(key.{Discovery.Escape(p.Property)}, global::System.Globalization.CultureInfo.InvariantCulture)")
		);
		return $"new global::Nullean.Plumb.RouteKey<{id}>(new[] {{ {names} }}, " +
			$"static (global::System.Collections.Generic.IReadOnlyList<string?> values, out {id} key) => " +
			$"{{ var read = {reads.Replace(" && ", " & ")}; key = read ? new {id}({values}) : default!; return read; }}, " +
			$"static key => new string?[] {{ {writes} }})";
	}

	private static bool IsValidEntity(ModuleInfo module)
	{
		if (!module.Entity.IsRecord)
			return false;
		// a resource there is one of has no id to look for
		if (Discovery.IsSingleton(module.Id))
			return true;
		var property = Properties(module.Entity).FirstOrDefault(p => p.Name == "Id");
		return property is { SetMethod: not null } && SymbolEqualityComparer.Default.Equals(property.Type, module.Id);
	}

	private static IEnumerable<IPropertySymbol> Properties(INamedTypeSymbol type)
	{
		for (var t = type; t is not null; t = t.BaseType)
		{
			foreach (var property in t.GetMembers().OfType<IPropertySymbol>())
				yield return property;
		}
	}

	private static void Routes(Compilation compilation, StringBuilder source, ModuleInfo module, List<Act> actions, bool events)
	{
		var space = module.Module.ContainingNamespace.IsGlobalNamespace ? null : module.Module.ContainingNamespace.ToDisplayString();
		var visibility = module.Module.DeclaredAccessibility == Accessibility.Public && module.Id.DeclaredAccessibility != Accessibility.Internal
			? "public"
			: "internal";
		var shape = new RouteShape(compilation, module);

		var body = new StringBuilder();
		body.AppendLine($"/// <summary>The typed routes of <see cref=\"{module.Module.Name}\"/>, as the host mapped it.</summary>");
		body.AppendLine($"{visibility} static class {module.Entity.Name}Routes");
		body.AppendLine("{");
		body.AppendLine(
			$"\tprivate static string Base => global::Nullean.Plumb.ModuleRoutes.Base(typeof({Discovery.Full(module.Module)}), {SymbolDisplay.FormatLiteral(shape.Pattern, true)});"
		);
		body.AppendLine($"\tpublic static string List({shape.ParentParameters}) => {shape.List};");
		body.AppendLine($"\tpublic static string New({shape.ParentParameters}) => List({shape.Parents}) + \"/new\";");
		body.AppendLine($"\tpublic static string Show({shape.ItemParameters}) => List({shape.ParentsOfItem}){shape.Segments};");
		body.AppendLine($"\tpublic static string Edit({shape.ItemParameters}) => Show({shape.Item}) + \"/edit\";");
		body.AppendLine($"\tpublic static string Delete({shape.ItemParameters}) => Show({shape.Item}) + \"/delete\";");
		var taken = new HashSet<string> { "List", "New", "Show", "Edit", "Delete", "Base" };
		if (events && taken.Add("Events"))
			body.AppendLine($"\tpublic static string Events({shape.ParentParameters}) => List({shape.Parents}) + \"/events\";");
		foreach (var action in actions)
		{
			var method = string.Concat(action.Name.Split('-').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
			if (!taken.Add(method))
				continue;
			body.AppendLine(
				action.Collection
					? $"\tpublic static string {method}({shape.ParentParameters}) => List({shape.Parents}) + \"/{action.Name}\";"
					: $"\tpublic static string {method}({shape.ItemParameters}) => Show({shape.Item}) + \"/{action.Name}\";"
			);
		}
		body.AppendLine("}");
		if (ClientWriter.Wanted(module) && !Discovery.IsSingleton(module.Id))
			body.Append(new ClientWriter(compilation, module, shape).Write(actions, visibility));
		if (space is null)
			source.Append(body);
		else
			source.AppendLine($"namespace {space}\n{{").Append(body).AppendLine("}");
	}

	private static bool HasRules(ITypeSymbol type) =>
		type.AllInterfaces.Any(i => i.Name == "IHaveConstraints") ||
		// an input declared in this project gets its interface from another generator, which this one cannot see
		type.GetAttributes().Any(a => a.AttributeClass?.Name == "ConstraintsAttribute") || type.GetMembers().Any(
			m => m.GetAttributes().Any(a => a.AttributeClass?.Name == "ConstraintAttribute")
		);

	// the registration of the code that reads one query record
	private static string? Binder(SourceProductionContext spc, INamedTypeSymbol query)
	{
		var properties = Discovery.PublicProperties(query).ToList();
		var constructible = query.IsRecord && !query.IsValueType && !query.IsAbstract && query.InstanceConstructors.Any(
			c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public
		) && !properties.Any(p => p.IsRequired);
		if (!constructible)
		{
			spc.ReportDiagnostic(Diagnostic.Create(QueryShape, Where(query), query.Name));
			return null;
		}
		var full = Discovery.Full(query);
		var assignments = new List<string>();
		var parameters = new List<string>();
		foreach (var property in properties.Where(p => p.SetMethod is { DeclaredAccessibility: Accessibility.Public }))
		{
			if (QueryRead(property) is { } read)
			{
				assignments.Add($"{Discovery.Escape(property.Name)} = {read}");
				parameters.Add(QueryParameter(property));
			}
			else
				spc.ReportDiagnostic(Diagnostic.Create(QueryProperty, Where(property), query.Name, property.Name, property.Type.ToDisplayString()));
		}
		var next = assignments.Count == 0 ? "current" : $"current with {{ {string.Join(", ", assignments)} }}";
		return $"global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, " +
			$"new global::Nullean.Plumb.QueryBinder<{full}>(static reader => {{ var current = new {full}(); return {next}; }}) " +
			$"{{ Parameters = new global::Nullean.Plumb.QueryParameter[] {{ {string.Join(", ", parameters)} }} }});";
	}

	// what a readable property is described as: itself when the framework knows the type, otherwise the text it is parsed from
	private static string QueryParameter(IPropertySymbol property)
	{
		const string create = "global::Nullean.Plumb.QueryParameter.";
		var name = $"\"{property.Name}\"";
		var value = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : property.Type;
		if (value.TypeKind == TypeKind.Enum && Discovery.IsFlags(value) && Discovery.SingleFlags(value) is { Count: > 0 } flags)
			return $"{create}Flags<{Discovery.Full(value)}>({name}, {string.Join(", ", flags.Select(f => $"\"{f}\""))})";
		if (value.TypeKind == TypeKind.Enum)
			return $"{create}Choice<{Discovery.Full(value)}>({name})";
		if (SortField(value) is { } field)
			return $"{create}Sorted<{Discovery.Full(field)}>({name})";
		if (value.SpecialType == SpecialType.System_String)
			return $"{create}Of<string>({name})";
		// a repeated key: the only other thing that reads is a list of strings
		if (Discovery.IsStrings(value) && Discovery.AllowedValues(property) is { } allowed)
			return $"{create}Many({name}, {string.Join(", ", allowed.Select(a => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(a, quote: true)))})";
		if (value is IArrayTypeSymbol or INamedTypeSymbol { TypeArguments.Length: 1, Name: "IReadOnlyList" or "List" or "IList" or "IEnumerable" })
			return $"{create}Of<string[]>({name})";
		var known =
			value is { SpecialType: (>= SpecialType.System_Boolean and <= SpecialType.System_Double) or SpecialType.System_DateTime } or
			{
				Name: "Guid" or "DateTimeOffset" or "DateOnly" or "TimeOnly" or "TimeSpan",
				ContainingNamespace.Name: "System"
			};
		return $"{create}Of<{(known ? Discovery.Full(value) : "string")}>({name})";
	}

	// the enum of a Sort<TField>, which Plumb reads and checks by name
	private static ITypeSymbol? SortField(ITypeSymbol type) =>
		type is INamedTypeSymbol
		{
			Name: "Sort",
			TypeArguments.Length: 1,
			ContainingNamespace: { Name: "Plumb", ContainingNamespace.Name: "Nullean" }
		} sort && sort.TypeArguments[0].TypeKind == TypeKind.Enum ? sort.TypeArguments[0] : null;

	private static string? QueryRead(IPropertySymbol property)
	{
		var type = property.Type;
		var current = $"current.{Discovery.Escape(property.Name)}";
		var name = $"\"{property.Name}\"";
		if (type.SpecialType == SpecialType.System_String)
			return type.NullableAnnotation == NullableAnnotation.Annotated ? $"reader.OptionalText({name}, {current})" : $"reader.Text({name}, {current})";

		// a repeated key fills a list of strings
		var item = type is IArrayTypeSymbol array
			? array.ElementType
			: type is INamedTypeSymbol { Name: "IReadOnlyList" or "List" or "IList" or "IEnumerable", TypeArguments.Length: 1 } list
				? list.TypeArguments[0]
				: null;
		if (item?.SpecialType == SpecialType.System_String)
			return $"reader.Texts({name}) is {{ }} all{property.Name} ? [.. all{property.Name}] : {current}";

		var value = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;
		var optional = !SymbolEqualityComparer.Default.Equals(value, type);
		if (value.SpecialType == SpecialType.System_Boolean)
			return optional ? null : $"reader.Flag({name}, {current})";
		if (SortField(value) is { } sortField)
			return $"reader.Order<{Discovery.Full(sortField)}>({name}, {current})";
		if (value.TypeKind == TypeKind.Enum && Discovery.IsFlags(value) && Discovery.SingleFlags(value).Count > 0)
			return $"reader.{(optional ? "OptionalFlags" : "Flags")}<{Discovery.Full(value)}>({name}, {current})";
		if (value.TypeKind == TypeKind.Enum)
			return $"reader.{(optional ? "OptionalChoice" : "Choice")}<{Discovery.Full(value)}>({name}, {current})";
		var parsable = value.AllInterfaces.Any(i => i.Name == "IParsable" && i.ContainingNamespace.ToDisplayString() == "System");
		return parsable ? $"reader.{(optional ? "Optional" : "Value")}<{Discovery.Full(value)}>({name}, {current})" : null;
	}

	private static void Registrations(
		SourceProductionContext spc,
		Compilation compilation,
		List<ModuleInfo> modules,
		List<ServiceModuleInfo> serviceModules,
		List<ITypeSymbol> inputs,
		List<string> binders
	)
	{
		var own = SymbolEqualityComparer.Default;
		var services = new List<string>();
		var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
		var own2 = Registered(compilation);
		foreach (var module in modules)
			Register(spc, compilation, own2, module.Service, module.Service.ContainingAssembly, services, seen);
		foreach (var module in serviceModules)
		{
			Register(spc, compilation, own2, module.Service, module.Service.ContainingAssembly, services, seen);
			services.Add(
				$"if (select.Includes(typeof({Discovery.Full(module.Module)}))) global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, " +
					$"new global::Nullean.Plumb.ServiceModuleRegistration(new {Discovery.Full(module.Module)}()));"
			);
		}
		foreach (var type in modules.Select(m => (ITypeSymbol)m.Entity).Concat(inputs).Distinct(own).OfType<ITypeSymbol>().Where(HasRules))
			services.Add(
				$"global::Nullean.Entities.Extensions.DependencyInjection.ConstraintServiceCollectionExtensions.AddConstraints<{Discovery.Full(type)}>(services);"
			);

		services.AddRange(binders);
		services.AddRange(NavEntries(compilation, modules));

		var slices = Discovery
			.PlumbAssemblies(compilation)
			.SelectMany(a => Discovery.Types(a.GlobalNamespace))
			.Where(t => !t.IsAbstract && t.TypeKind == TypeKind.Class && compilation.IsSymbolAccessibleWithin(t, compilation.Assembly))
			.Where(t => t.AllInterfaces.Any(i => i.Name == "IModule" && i.ContainingNamespace.ToDisplayString() == "Nullean.Plumb"))
			.ToList();

		var source = new StringBuilder();
		source.AppendLine("namespace Microsoft.Extensions.DependencyInjection");
		source.AppendLine("{");
		source.AppendLine("\tinternal static class PlumbGeneratedServices");
		source.AppendLine("\t{");
		source.AppendLine(
			"\t\t/// <summary>Registers every module's service (and what it needs) and the constraints of every entity and action input. <paramref name=\"only\"/> names the modules to expose, when not all of them.</summary>"
		);
		source.AppendLine(
			"\t\tpublic static global::Nullean.Plumb.PlumbBuilder AddModules(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, global::System.Action<global::Nullean.Plumb.ModuleList>? only = null)"
		);
		source.AppendLine("\t\t{");
		source.AppendLine("\t\t\tvar select = global::Nullean.Plumb.ModuleList.From(only);");
		foreach (var line in services)
			source.AppendLine("\t\t\t" + line);
		source.AppendLine("\t\t\treturn global::Nullean.Plumb.PlumbBuilder.Create(services, select);");
		source.AppendLine("\t\t}");
		source.AppendLine("\t}");
		source.AppendLine("}");
		source.AppendLine("namespace Microsoft.AspNetCore.Builder");
		source.AppendLine("{");
		source.AppendLine("\tinternal static class PlumbGeneratedRoutes");
		source.AppendLine("\t{");
		source.AppendLine("\t\t/// <summary>Maps every module. Conventions added to the returned group apply to all of them.</summary>");
		source.AppendLine(
			"\t\tpublic static global::Microsoft.AspNetCore.Routing.RouteGroupBuilder MapModules(this global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app, string prefix = \"\")"
		);
		source.AppendLine("\t\t{");
		var known = modules
			.Select(m => $"typeof({Discovery.Full(m.Module)})")
			.Concat(serviceModules.Select(m => $"typeof({Discovery.Full(m.Module)})"))
			.Concat(slices.Select(s => $"typeof({Discovery.Full(s)})"));
		source.AppendLine($"\t\t\tvar chosen = global::Nullean.Plumb.ModuleMapping.Selection(app{string.Concat(known.Select(k => ", " + k))});");
		source.AppendLine("\t\t\tvar all = global::Nullean.Plumb.ModuleMapping.MapModuleGroup(app, prefix);");
		foreach (var module in modules)
		{
			var entity = Discovery.Full(module.Entity);
			var id = Discovery.Full(module.Id);
			source.AppendLine($"\t\t\tif (chosen(typeof({Discovery.Full(module.Module)})))");
			source.AppendLine($"\t\t\tglobal::Nullean.Plumb.ModuleMapping.MapModule(all, new {Discovery.Full(module.Module)}(),");
			if (Discovery.IsSingleton(module.Id))
			{
				source.AppendLine($"\t\t\t\tnew global::Nullean.Plumb.EntityShape<{entity}, {id}>(static x => default, static (x, id) => x,");
				source.AppendLine("\t\t\t\t\tglobal::Nullean.Plumb.RouteKey.OfSingleton()));");
				continue;
			}
			source.AppendLine($"\t\t\t\tnew global::Nullean.Plumb.EntityShape<{entity}, {id}>(static x => x.Id, static (x, id) => x with {{ Id = id }},");
			source.AppendLine($"\t\t\t\t\t{RouteKey(module.Id)}));");
		}
		foreach (var slice in slices)
			source.AppendLine(
				$"\t\t\tif (chosen(typeof({Discovery.Full(slice)}))) ((global::Nullean.Plumb.IModule)new {Discovery.Full(slice)}()).AddRoutes(all);"
			);
		source.AppendLine("\t\t\treturn all;");
		source.AppendLine("\t\t}");
		source.AppendLine("\t}");
		source.AppendLine("}");
		Add(spc, "PlumbRegistrations.g.cs", source.ToString());
	}

	// what navigation knows of each module: its title and place, and the module it sits under when its pattern is that module's, a record and more
	private static IEnumerable<string> NavEntries(Compilation compilation, List<ModuleInfo> modules)
	{
		var patterns = modules.Select(m => (Module: m, Pattern: Discovery.DeclaredPattern(compilation, m) ?? Discovery.Pattern(m.Entity.Name))).ToList();
		foreach (var (module, pattern) in patterns)
		{
			var attribute = module.Module.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == "NavAttribute");
			var title = attribute?.ConstructorArguments.FirstOrDefault().Value as string ?? NavTitle(module.Entity.Name);
			var order = attribute?.NamedArguments.FirstOrDefault(a => a.Key == "Order").Value.Value is int o ? o : 0;
			var hidden = attribute?.NamedArguments.FirstOrDefault(a => a.Key == "Hidden").Value.Value is true;

			var segments = pattern.Split('/').Where(p => p.Length > 0).ToList();
			var parent = "null";
			var parameter = "null";
			// the longest start of the pattern that is another module's, followed by one parameter and then more path
			for (var i = segments.Count - 2; i >= 1; i--)
			{
				var names = Discovery.Parameters(segments[i]);
				if (names.Count != 1 || !segments[i].StartsWith("{", System.StringComparison.Ordinal))
					continue;
				var start = "/" + string.Join("/", segments.Take(i));
				var (owner, _) = patterns.FirstOrDefault(p => p.Pattern == start && !SymbolEqualityComparer.Default.Equals(p.Module.Module, module.Module));
				if (owner is null || !Discovery.IsParsable(owner.Id))
					continue;
				parent = $"typeof({Discovery.Full(owner.Module)})";
				parameter = SymbolDisplay.FormatLiteral(names[0], true);
				break;
			}
			yield return $"if (select.Includes(typeof({Discovery.Full(module.Module)}))) " +
				"global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, " +
				$"new global::Nullean.Plumb.NavEntry(typeof({Discovery.Full(module.Module)}), {SymbolDisplay.FormatLiteral(title, true)}, {order}, " +
				$"{(hidden ? "true" : "false")}, {parent}, {parameter}));";
		}
	}

	// the entity in the plural, as words: TeamMember is "Team members"
	private static string NavTitle(string entity)
	{
		var words = Discovery.Pattern(entity).Substring(1).Replace('-', ' ');
		return char.ToUpperInvariant(words[0]) + words.Substring(1);
	}

	// the service, and each constructor dependency that has exactly one possible implementation
	private static void Register(
		SourceProductionContext spc,
		Compilation compilation,
		HashSet<INamedTypeSymbol> registered,
		INamedTypeSymbol type,
		IAssemblySymbol home,
		List<string> lines,
		HashSet<INamedTypeSymbol> seen
	)
	{
		const string adds = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAdd";
		if (!seen.Add(type) || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
			return;

		var implementation = type;
		if (type.TypeKind == TypeKind.Interface || type.IsAbstract)
		{
			var candidates = Discovery
				.Types(home.GlobalNamespace)
				.Concat(Discovery.Types(type.ContainingAssembly.GlobalNamespace))
				.Where(
					t => !t.IsAbstract && t.TypeKind == TypeKind.Class && !t.IsGenericType && compilation.IsSymbolAccessibleWithin(t, compilation.Assembly) &&
						(t.AllInterfaces.Contains(type, SymbolEqualityComparer.Default) || SymbolEqualityComparer.Default.Equals(t.BaseType, type))
				)
				.Distinct(SymbolEqualityComparer.Default)
				.OfType<INamedTypeSymbol>()
				.ToList();
			if (candidates.Count != 1)
			{
				if (Lifetime(type) != "External" && !registered.Contains(type) && type.Locations.Any(l => l.IsInSource))
					spc.ReportDiagnostic(Diagnostic.Create(AmbiguousService, type.Locations[0], type.Name, candidates.Count));
				return;
			}
			implementation = candidates[0];
		}

		// the class says it, or what it implements does
		var lifetime = Lifetime(implementation) is { Length: > 0 } own ? own : Lifetime(type);
		if (lifetime == "External")
			return;
		if (
			lifetime.Length == 0 && !registered.Contains(implementation) && !registered.Contains(type) && implementation.Locations.Any(l => l.IsInSource) &&
			StateField(implementation) is { } field
		)
			spc.ReportDiagnostic(Diagnostic.Create(StatefulScoped, implementation.Locations[0], implementation.Name, field));
		var add = adds + (lifetime.Length == 0 ? "Scoped" : lifetime);
		lines.Add(
			SymbolEqualityComparer.Default.Equals(type, implementation)
				? $"{add}<{Discovery.Full(type)}>(services);"
				: $"{add}<{Discovery.Full(type)}, {Discovery.Full(implementation)}>(services);"
		);

		var constructor = implementation
			.InstanceConstructors
			.Where(c => c.DeclaredAccessibility == Accessibility.Public)
			.OrderByDescending(c => c.Parameters.Length)
			.FirstOrDefault();
		foreach (var parameter in constructor?.Parameters ?? [])
		{
			// only what the application itself declares: framework services are the framework's to register
			if (parameter.Type is INamedTypeSymbol dependency && dependency.Locations.Any() && !IsFramework(dependency))
				Register(spc, compilation, registered, dependency, home, lines, seen);
		}
	}

	// what the app registers itself, as in services.AddSingleton<INoteStore, InMemoryNoteStore>(): it has said what the service is
	private static HashSet<INamedTypeSymbol> Registered(Compilation compilation)
	{
		var found = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
		foreach (var tree in compilation.SyntaxTrees)
		{
			var model = (SemanticModel?)null;
			foreach (var name in tree.GetRoot().DescendantNodes().OfType<GenericNameSyntax>())
			{
				var id = name.Identifier.Text;
				if (
					!(id.StartsWith("Add", System.StringComparison.Ordinal) || id.StartsWith("TryAdd", System.StringComparison.Ordinal)) ||
					!(id.EndsWith("Singleton", System.StringComparison.Ordinal) || id.EndsWith("Scoped", System.StringComparison.Ordinal) || id.EndsWith(
						"Transient",
						System.StringComparison.Ordinal
					))
				)
					continue;
				model ??= compilation.GetSemanticModel(tree);
				foreach (var argument in name.TypeArgumentList.Arguments)
				{
					if (model.GetTypeInfo(argument).Type is INamedTypeSymbol type)
						found.Add(type);
				}
			}
		}
		return found;
	}

	// what [PlumbService] says of a type or of what it implements: Scoped, Singleton, Transient or External, or empty
	private static string Lifetime(INamedTypeSymbol type)
	{
		foreach (var candidate in new[] { type }.Concat(type.AllInterfaces).Concat(BaseTypes(type)))
		{
			var attribute = candidate.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == "PlumbServiceAttribute");
			if (attribute is { ConstructorArguments.Length: 1 } && attribute.ConstructorArguments[0].Value is int value)
				return value switch
				{
					0 => "Scoped",
					1 => "Singleton",
					2 => "Transient",
					_ => "External"
				};
		}
		return "";
	}

	private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
	{
		for (var b = type.BaseType; b is not null && b.SpecialType != SpecialType.System_Object; b = b.BaseType)
			yield return b;
	}

	// a collection the service holds in a field it writes: with a scoped lifetime every request starts it empty
	private static string? StateField(INamedTypeSymbol type) =>
		type
			.GetMembers()
			.OfType<IFieldSymbol>()
			.Where(
				f => !f.IsStatic && !f.IsConst && !f.IsImplicitlyDeclared && f.Type is INamedTypeSymbol t && t
					.ContainingNamespace
					.ToDisplayString()
					.StartsWith("System.Collections", System.StringComparison.Ordinal)
			)
			.Select(f => f.Name)
			.FirstOrDefault();

	private static bool IsFramework(ITypeSymbol type)
	{
		var assembly = type.ContainingAssembly?.Name ?? "";
		return assembly.StartsWith("System", System.StringComparison.Ordinal) || assembly.StartsWith(
			"Microsoft",
			System.StringComparison.Ordinal
		) || assembly == "netstandard" || assembly == "mscorlib";
	}

	private static void JsonTypes(
		SourceProductionContext spc,
		Compilation compilation,
		List<ModuleInfo> modules,
		List<(ITypeSymbol Type, string Module)> jobTypes
	)
	{
		var exposesJson = compilation.SyntaxTrees.Any(
			tree => tree.GetRoot(spc.CancellationToken).DescendantNodes().OfType<MemberAccessExpressionSyntax>().Any(a => a.Name.Identifier.Text == "AddJson")
		);
		if (!exposesJson)
			return;

		var contexts = Discovery.Types(compilation.Assembly.GlobalNamespace).Where(t => t.BaseType?.Name == "JsonSerializerContext").ToList();
		if (contexts.Count == 0)
			return;

		var listed = new HashSet<string>(
			contexts
				.SelectMany(c => c.GetAttributes())
				.Where(a => a.AttributeClass?.Name == "JsonSerializableAttribute" && a.ConstructorArguments.Length > 0)
				.Select(a => a.ConstructorArguments[0].Value)
				.OfType<ITypeSymbol>()
				.Select(Discovery.Full)
		);

		var list = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyList`1");
		var missing = new List<(ITypeSymbol Type, string Module)>();
		foreach (var module in modules)
		{
			foreach (var type in new ITypeSymbol?[] { module.Entity, list?.Construct(module.Entity) })
			{
				if (type is not null && !listed.Contains(Discovery.Full(type)))
					missing.Add((type, module.Module.Name));
			}
		}
		foreach (var (type, module) in jobTypes)
		{
			if (!listed.Contains(Discovery.Full(type)) && !missing.Any(m => SymbolEqualityComparer.Default.Equals(m.Type, type)))
				missing.Add((type, module));
		}
		// each report carries every type missing from the context, so one quick fix adds them all
		var all = string.Join("|", missing.Select(m => m.Type.ToDisplayString()).Distinct());
		var properties = System.Collections.Immutable.ImmutableDictionary<string, string?>.Empty.Add("types", all);
		foreach (var (type, module) in missing)
			spc.ReportDiagnostic(Diagnostic.Create(MissingJson, Where(contexts[0]), properties, type.ToDisplayString(), module));
	}
}
