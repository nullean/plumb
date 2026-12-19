using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.AspNetCore.Http;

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

	/// <summary>Puts a value in a path that has a parameter for it, as a module under another record does.</summary>
	public static string Fill(string path, string name, object value) =>
		Paths.Fill(
			path,
			found => found.Equals(name, StringComparison.OrdinalIgnoreCase) ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null
		);

	internal static void Use(ModulePaths paths) => Current.Value = paths;
}

internal sealed class ModulePaths : ConcurrentDictionary<Type, string>
{
	private readonly ConcurrentDictionary<string, int> _names = new();

	// whether a module answers GET on its list and on an item, so navigation links only to pages that exist
	public ConcurrentDictionary<Type, (bool List, bool Show)> Linkable { get; } = new();

	// endpoint names are unique in an app, so a module mapped a second time is numbered
	public string OperationName(string name) => _names.AddOrUpdate(name, 1, static (_, taken) => taken + 1) is var n && n > 1 ? $"{name}{n}" : name;
}

/// <summary>What a module declares, so a page can offer only what is there. Actions that take input are not listed.</summary>
public sealed record ModuleOperations(bool Create, bool Update, bool Delete, IReadOnlyList<string> ItemActions, IReadOnlyList<string> CollectionActions)
{
	/// <summary>The item actions that can be asked of several rows at once.</summary>
	public IReadOnlyList<string> BulkActions { get; init; } = [];

	/// <summary>The actions that take an input record, by name, with the type of the record. A page does not offer them; an agent can call them.</summary>
	public IReadOnlyDictionary<string, Type> InputActions { get; init; } = new Dictionary<string, Type>();

	/// <summary>The uploads of an item: each takes a file, so a page offers a form with a file input.</summary>
	public IReadOnlyList<string> Uploads { get; init; } = [];

	/// <summary>The module takes rows by <c>POST /import</c>, so a list page offers a form with a file input.</summary>
	public bool Import { get; init; }

	/// <summary>Every upload of an item, by name, with or without a form: <c>POST {item}/{name}</c> takes a file. An agent calls them with the file as base64.</summary>
	public IReadOnlyList<string> UploadRoutes { get; init; } = [];

	/// <summary>The downloads of an item, by name: <c>GET {item}/{name}</c> answers with a file.</summary>
	public IReadOnlyList<string> Downloads { get; init; } = [];
}

/// <summary>On every endpoint of a module: which module it is, the path it was mapped under and what it declares.</summary>
public sealed class ModuleEndpoint(Type module, string basePath, ModuleOperations operations)
{
	public Type Module { get; } = module;
	public string BasePath { get; } = basePath;

	/// <summary>The path of the module in this request: <see cref="BasePath"/> with its parameters filled, after the request's <c>PathBase</c>.</summary>
	public string Path(HttpContext context) => context.Request.PathBase + Paths.Fill(BasePath, name => context.Request.RouteValues[name]?.ToString());

	/// <summary>The path of one item of the module in this request.</summary>
	public string? ItemPath(HttpContext context, object item) => Item is { } own ? Path(context) + own(item) : null;

	// an item's own segments after the module's path
	internal Func<object, string>? Item { get; init; }
	public ModuleOperations Operations { get; } = operations;

	/// <summary>What the query record of the list reads; empty when it has none.</summary>
	public IReadOnlyList<QueryParameter> Query { get; init; } = [];
	internal Dictionary<string, OperationGuard> Guards { get; init; } = [];
}
