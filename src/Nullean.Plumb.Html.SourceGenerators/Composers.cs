using Microsoft.CodeAnalysis;
using Nullean.Plumb.SourceGenerators;

namespace Nullean.Plumb.Html.SourceGenerators;

/// <summary>A composer class, and the interface of it that is called.</summary>
internal sealed class Composer(INamedTypeSymbol type, INamedTypeSymbol contract)
{
	public INamedTypeSymbol Type { get; } = type;
	public INamedTypeSymbol Contract { get; } = contract;
	public bool Used { get; set; }

	/// <summary>The expression that composes, from <paramref name="argument"/> and a <c>context</c> in scope.</summary>
	public string Call(string argument) =>
		$"await (({Composers.Annotated(Contract)})global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions" +
			$".GetRequiredService<{Composers.Annotated(Type)}>(context.RequestServices)).Compose({argument}, context).ConfigureAwait(false)";
}

/// <summary>The classes of this assembly that build view and layout models.</summary>
internal sealed class Composers
{
	public static readonly DiagnosticDescriptor Ambiguous = new(
		"PLMB021",
		"Two composers for one model",
		"'{0}' and '{1}' both compose {2}: keep one",
		"Nullean.Plumb",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true
	);

	public static readonly DiagnosticDescriptor Unused = new(
		"PLMB011",
		"A composer nothing uses",
		"'{0}' is never called: {1}",
		"Nullean.Plumb",
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true
	);

	private readonly SourceProductionContext _context;
#pragma warning disable IDE0028 // a comparer cannot go in a collection expression
	private readonly Dictionary<ITypeSymbol, Composer> _pages = new(SymbolEqualityComparer.Default);
	private readonly Dictionary<ISymbol, Composer> _moduleLayouts = new(SymbolEqualityComparer.Default);
	private readonly List<(Composer Composer, ITypeSymbol Model)> _closed = [];
	private readonly HashSet<INamedTypeSymbol> _registered = new(SymbolEqualityComparer.Default);
#pragma warning restore IDE0028
	private INamedTypeSymbol? _open;
	private bool _openUsed;

	public Composer? Layout { get; private set; }

	/// <summary>The classes to register: every one the generated code resolves, closed ones included.</summary>
	public IEnumerable<string> Registrations => _registered.Select(Annotated).OrderBy(t => t, System.StringComparer.Ordinal);

	public static string Annotated(ITypeSymbol type) =>
		type.ToDisplayString(
			SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)
		);

	public Composers(SourceProductionContext context, Compilation compilation)
	{
		_context = context;
		var view = compilation.GetTypeByMetadataName("Nullean.Plumb.Html.IViewComposer`2");
		var layout = compilation.GetTypeByMetadataName("Nullean.Plumb.Html.ILayoutComposer`1");
		var moduleLayout = compilation.GetTypeByMetadataName("Nullean.Plumb.Html.ILayoutComposer`2");
		foreach (var type in Discovery.Types(compilation.Assembly.GlobalNamespace))
		{
			if (type.IsAbstract || type.TypeKind != TypeKind.Class)
				continue;
			foreach (var contract in type.AllInterfaces)
			{
				var definition = contract.OriginalDefinition;
				if (SymbolEqualityComparer.Default.Equals(definition, view))
					AddView(type, contract);
				else if (SymbolEqualityComparer.Default.Equals(definition, layout))
					AddLayout(type, contract);
				else if (SymbolEqualityComparer.Default.Equals(definition, moduleLayout))
					AddModuleLayout(type, contract);
			}
		}
	}

	/// <summary>The composer of the page that is given <paramref name="model"/>: its own, or else the generic one.</summary>
	public Composer? Page(INamedTypeSymbol model)
	{
		if (_pages.TryGetValue(model, out var own))
		{
			own.Used = true;
			_openUsed = true;
			return own;
		}
		if (_open is null)
			return null;
		_openUsed = true;
		var closed = _open.Construct(model);
		var contract = closed.AllInterfaces.First(
			i => i.Name == "IViewComposer" && i.TypeArguments.Length == 2 && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], model)
		);
		_ = _registered.Add(closed);
		return new Composer(closed, contract);
	}

	public Composer? ModuleLayout(INamedTypeSymbol module)
	{
		if (!_moduleLayouts.TryGetValue(module, out var composer))
			return null;
		composer.Used = true;
		_ = _registered.Add(composer.Type);
		return composer;
	}

	/// <summary>Call when the app's layout is there to be given the model.</summary>
	public void UseLayout()
	{
		if (Layout is null)
			return;
		Layout.Used = true;
		_ = _registered.Add(Layout.Type);
	}

	public void ReportUnused()
	{
		foreach (var (composer, model) in _closed.Where(c => !c.Composer.Used))
			Report(composer.Type, $"no .cshtml page is given {model.ToDisplayString()}");
		if (_open is not null && !_openUsed)
			Report(_open, "there is no .cshtml page to compose for");
		if (Layout is { Used: false })
			Report(Layout.Type, "there is no Common/Layout.cshtml");
		foreach (var composer in _moduleLayouts.Values.Where(c => !c.Used))
			Report(composer.Type, $"'{composer.Contract.TypeArguments[0].Name}' has no Layout.cshtml in its folder");
	}

	public void Report(INamedTypeSymbol composer, string why) =>
		_context.ReportDiagnostic(Diagnostic.Create(Unused, composer.Locations.FirstOrDefault(l => l.IsInSource), composer.Name, why));

	private void AddView(INamedTypeSymbol type, INamedTypeSymbol contract)
	{
		var model = contract.TypeArguments[0];
		if (!type.IsGenericType)
		{
			if (_pages.TryGetValue(model, out var first))
			{
				Clash(first.Type, type, model.ToDisplayString());
				return;
			}
			var composer = new Composer(type, contract);
			_pages.Add(model, composer);
			_closed.Add((composer, model));
			_ = _registered.Add(type);
		}
		else if (type.TypeParameters.Length == 1 && SymbolEqualityComparer.Default.Equals(model, type.TypeParameters[0]))
		{
			if (_open is not null)
				Clash(_open, type, "every page");
			else
				_open = type;
		}
		else
			Report(type, "a generic composer is AppComposer<TModel> : IViewComposer<TModel, …>");
	}

	private void AddLayout(INamedTypeSymbol type, INamedTypeSymbol contract)
	{
		if (type.IsGenericType)
			Report(type, "a layout composer is not generic");
		else if (Layout is not null)
			Clash(Layout.Type, type, "Common/Layout");
		else
			Layout = new Composer(type, contract);
	}

	private void AddModuleLayout(INamedTypeSymbol type, INamedTypeSymbol contract)
	{
		var module = contract.TypeArguments[0];
		if (type.IsGenericType)
			Report(type, "a layout composer is not generic");
		else if (_moduleLayouts.TryGetValue(module, out var first))
			Clash(first.Type, type, $"the layout of {module.Name}");
		else
			_moduleLayouts.Add(module, new Composer(type, contract));
	}

	private void Clash(INamedTypeSymbol first, INamedTypeSymbol second, string what) =>
		_context.ReportDiagnostic(Diagnostic.Create(Ambiguous, second.Locations.FirstOrDefault(l => l.IsInSource), first.Name, second.Name, what));
}
