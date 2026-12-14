using System.Collections.Concurrent;
using System.ComponentModel;

namespace Nullean.Plumb;

/// <summary>
/// Where each module lives in the app serving the current request, so a route prefix is honoured. The generated typed routes read it;
/// outside a request they answer with the module's own pattern.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ModuleRoutes
{
	// per request, not per process: two apps in one process (a test, say) may mount the same module in different places
	private static readonly AsyncLocal<ModulePaths?> Current = new();

	public static string Base(Type module, string fallback) => Current.Value?.GetValueOrDefault(module) ?? fallback;

	internal static void Use(ModulePaths paths) => Current.Value = paths;
}

internal sealed class ModulePaths : ConcurrentDictionary<Type, string>
{
	private readonly ConcurrentDictionary<string, int> _names = new();

	// endpoint names are unique in an app, so a module mapped a second time is numbered
	public string OperationName(string name) => _names.AddOrUpdate(name, 1, static (_, taken) => taken + 1) is var n && n > 1 ? $"{name}{n}" : name;
}

/// <summary>What a module declares, so a page can offer only what is there. Actions that take input are not listed.</summary>
public sealed record ModuleOperations(bool Create, bool Update, bool Delete, IReadOnlyList<string> ItemActions, IReadOnlyList<string> CollectionActions);

/// <summary>On every endpoint of a module: which module it is, the path it was mapped under and what it declares.</summary>
public sealed class ModuleEndpoint(Type module, string basePath, ModuleOperations operations)
{
	public Type Module { get; } = module;
	public string BasePath { get; } = basePath;
	public ModuleOperations Operations { get; } = operations;
	internal Dictionary<string, OperationGuard> Guards { get; init; } = [];
}
