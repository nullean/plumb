using Microsoft.CodeAnalysis;

namespace Nullean.Plumb.SourceGenerators;

/// <summary>What the typed routes and the client both need to write a module's paths: the parents a path takes, and the item's own segments.</summary>
internal sealed class RouteShape
{
	public RouteShape(Compilation compilation, ModuleInfo module)
	{
		var id = Discovery.Full(module.Id);
		Pattern = Discovery.DeclaredPattern(compilation, module) ?? Discovery.Pattern(module.Entity.Name);
		var parameters = Discovery.Parameters(Pattern);
		var singleton = Discovery.IsSingleton(module.Id);
		var key = singleton ? [] : Discovery.IsParsable(module.Id) ? null : Discovery.KeyParts(module.Id);

		// what the path needs before the item's own segments: each parameter of the pattern, from the key where it has it
		var parents = parameters.Select((name, i) =>
		{
			var part = key?.FirstOrDefault(p => string.Equals(p.Name, name, System.StringComparison.OrdinalIgnoreCase));
			return (Name: name, Type: part is null ? "object" : Discovery.Full(part.Type), Argument: $"parent{i}", part?.Property);
		}).ToList();
		var own = key?.Where(p => !parameters.Contains(p.Name, System.StringComparer.OrdinalIgnoreCase)).ToList();
		var loose = parents.Where(p => p.Property is null).ToList();

		ParentParameters = string.Join(", ", parents.Select(p => $"{p.Type} {p.Argument}"));
		Parents = string.Join(", ", parents.Select(p => p.Argument));
		ItemParameters = string.Join(", ", loose.Select(p => $"{p.Type} {p.Argument}").Concat(singleton ? [] : [$"{id} id"]));
		Item = string.Join(", ", loose.Select(p => p.Argument).Concat(singleton ? [] : ["id"]));
		ParentsOfItem = string.Join(", ", parents.Select(p => p.Property is null ? p.Argument : $"id.{Discovery.Escape(p.Property)}"));
		var values = own is null
			? ["id.ToString()!"]
			: own.Select(
				p => $"global::System.Convert.ToString(id.{Discovery.Escape(p.Property)}, global::System.Globalization.CultureInfo.InvariantCulture)!"
			).ToList();
		Segments = string.Concat(values.Select(v => $" + \"/\" + global::System.Uri.EscapeDataString({v})"));
		List = parents.Aggregate("Base", (path, p) => $"global::Nullean.Plumb.ModuleRoutes.Fill({path}, \"{p.Name}\", {p.Argument})");

		// a client has no mapped path to fill: it writes the pattern out, relative to where the modules are mapped
		ClientList = Written(Pattern, name => parents.First(p => p.Name == name).Argument);
		var itemList = Written(
			Pattern,
			name => parents.First(p => p.Name == name) is { Property: { } property }
				? $"id.{Discovery.Escape(property)}"
				: parents.First(p => p.Name == name).Argument
		);
		ClientItem = itemList + Segments;
	}

	public string Pattern { get; }

	public string ParentParameters { get; }

	public string Parents { get; }

	public string ItemParameters { get; }

	public string Item { get; }

	public string ParentsOfItem { get; }

	public string Segments { get; }

	public string List { get; }

	public string ClientList { get; }

	public string ClientItem { get; }

	private static string Written(string pattern, System.Func<string, string> argument)
	{
		var parts = new List<string>();
		var at = 0;
		foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(pattern, @"\{\*{0,2}([^{}:=?*]+)[^{}]*\}"))
		{
			parts.Add(Literal(pattern.Substring(at, match.Index - at)));
			parts.Add($"Segment({argument(match.Groups[1].Value)})");
			at = match.Index + match.Length;
		}
		if (at < pattern.Length || parts.Count == 0)
			parts.Add(Literal(pattern.Substring(at)));
		return string.Join(" + ", parts);
	}

	private static string Literal(string text) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, true);
}
