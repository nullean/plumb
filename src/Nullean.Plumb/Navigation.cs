using System.ComponentModel;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb;

/// <summary>
/// How a module shows in <see cref="Navigation"/>. Without it a module is titled after its entity in the plural (<c>Note</c> is
/// "Notes", <c>TeamMember</c> is "Team members"), after the modules that say an <see cref="Order"/> and in the order they are found.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class NavAttribute(string? title = null) : Attribute
{
	/// <summary>What the link says.</summary>
	public string? Title { get; } = title;

	/// <summary>Where the link goes: lower first. Modules that say nothing come at 0, in the order the generator found them.</summary>
	public int Order { get; init; }

	/// <summary>Leave the module out of the navigation. Its pages are still in the breadcrumbs of the pages under it.</summary>
	public bool Hidden { get; init; }
}

/// <summary>One link of the navigation or of the breadcrumbs. Styling is the layout's.</summary>
/// <param name="Title">What the link says.</param>
/// <param name="Href">Where it goes, after the request's <c>PathBase</c>.</param>
/// <param name="Current">The request is in this section (navigation) or on this page (the last breadcrumb).</param>
public sealed record NavItem(string Title, string Href, bool Current);

/// <summary>What the generator knows of a module for <see cref="Navigation"/>. The generated <c>AddModules()</c> registers one for each module.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record NavEntry(Type Module, string Title, int Order, bool Hidden, Type? Parent = null, string? ParentParameter = null);

/// <summary>
/// The modules of this app as links, and where a request is among them. A layout asks with <c>@this.PlumbNav()</c> and
/// <c>@this.PlumbBreadcrumbs()</c> in Nullean.Plumb.Html. Every link follows where the host mapped the module, including a route prefix and
/// the request's <c>PathBase</c>.
/// </summary>
public sealed class Navigation
{
	private readonly ModulePaths _paths;
	private readonly NavEntry[] _entries;

	internal Navigation(ModulePaths paths, IEnumerable<NavEntry> entries)
	{
		_paths = paths;
		_entries = [.. entries];
	}

	/// <summary>
	/// A link to the list of each module that has one, is not <see cref="NavAttribute.Hidden"/> and does not sit under another
	/// record. The one with the longest path the request is under is current.
	/// </summary>
	public IReadOnlyList<NavItem> Items(HttpContext context)
	{
		var request = context.Request;
		var found = _entries
			.Where(e => !e.Hidden && Listed(e.Module) && _paths.TryGetValue(e.Module, out var path) && !path.Contains('{', StringComparison.Ordinal))
			.OrderBy(e => e.Order)
			.Select(e => (e.Title, Path: _paths[e.Module]))
			.ToList();
		var current = found.Where(f => request.Path.StartsWithSegments(f.Path)).OrderByDescending(f => f.Path.Length).Select(f => f.Path).FirstOrDefault();
		return [.. found.Select(f => new NavItem(f.Title, request.PathBase + f.Path, f.Path == current))];
	}

	/// <summary>
	/// The way down to this page: for a module under another record, that module's list, the record and then this module's list.
	/// <paramref name="page"/> is what the page is called, when it is not the list: a last link to the page itself, which is current.
	/// Empty on a request no module answered.
	/// </summary>
	public IReadOnlyList<NavItem> Breadcrumbs(HttpContext context, string? page = null)
	{
		if (context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>() is not { } endpoint)
			return [];

		var request = context.Request;

		string Filled(string path) => Paths.Fill(path, name => request.RouteValues[name]?.ToString());

		var chain = new List<NavEntry>();
		for (var entry = Find(endpoint.Module); entry is not null && chain.Count < _entries.Length; entry = entry.Parent is null ? null : Find(entry.Parent))
			chain.Add(entry);
		chain.Reverse();

		var crumbs = new List<NavItem>();
		var here = Filled(_paths.GetValueOrDefault(endpoint.Module, ""));
		var onList = string.Equals(request.Path.Value?.TrimEnd('/'), here, StringComparison.OrdinalIgnoreCase);
		for (var i = 0; i < chain.Count; i++)
		{
			var entry = chain[i];
			if (!_paths.TryGetValue(entry.Module, out var path))
				continue;
			var last = i == chain.Count - 1;
			if (Listed(entry.Module))
				crumbs.Add(new NavItem(entry.Title, request.PathBase + Filled(path), last && (onList || page is null)));
			// the record this module's pages are under, for the module it comes before
			if (!last && chain[i + 1].ParentParameter is { } name && Shown(entry.Module) && request.RouteValues[name]?.ToString() is { } value)
				crumbs.Add(new NavItem(value, request.PathBase + Filled(path) + "/" + Uri.EscapeDataString(value), false));
		}
		if (!onList && page is not null)
			crumbs.Add(new NavItem(page, request.PathBase + request.Path, true));
		return crumbs;
	}

	private NavEntry? Find(Type module) => _entries.FirstOrDefault(e => e.Module == module);

	private bool Listed(Type module) => _paths.Linkable.TryGetValue(module, out var has) && has.List;

	private bool Shown(Type module) => _paths.Linkable.TryGetValue(module, out var has) && has.Show;
}
