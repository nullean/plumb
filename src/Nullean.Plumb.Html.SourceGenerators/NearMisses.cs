using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Nullean.Plumb.Html.SourceGenerators;

/// <summary>
/// Pages are found by their folder and file name, so a typo in either is a page that is silently never used and a default page that
/// answers in its place. These are the typos the build can name: a file one edit from a page name, and a folder one or two edits from a
/// module's with a page in it.
/// </summary>
internal static class NearMisses
{
	public static readonly DiagnosticDescriptor File = new(
		"PLMB019",
		"A page name that is one typo away",
		"'{0}' is not a page of the module: it looks like '{1}', which is found by that exact name, so rename it, or start the name with '_' if it is not a page",
		"Nullean.Plumb",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true
	);

	public static readonly DiagnosticDescriptor Folder = new(
		"PLMB020",
		"A page folder that is no module's",
		"The folder '{0}' holds '{1}' and is no module's, so the page is never used. It looks like the folder '{2}' of '{3}', so rename the folder or the module.",
		"Nullean.Plumb",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true
	);

	private static readonly string[] Pages = ["ListPage", "ShowPage", "FormPage", "Layout", "ErrorPage"];

	/// <param name="spc">Where the errors go.</param>
	/// <param name="files">Each page file of the project: its folder, its name without the extension, and its path.</param>
	/// <param name="modules">The module folders of this project, with the module each belongs to.</param>
	public static void Report(
		SourceProductionContext spc,
		IEnumerable<(string Folder, string Name, string Path)> files,
		IReadOnlyDictionary<string, string> modules
	)
	{
		foreach (var (folder, name, path) in files)
		{
			if (name.StartsWith("_", System.StringComparison.Ordinal))
				continue;
			var where = Location.Create(path, TextSpan.FromBounds(0, 0), new LinePositionSpan());

			// in a module's own folder, a name that is nearly a page's
			if (modules.ContainsKey(folder) || folder == "Common")
			{
				var near = Pages.FirstOrDefault(
					p => name != p && Distance(name, p) <= (string.Equals(name, p, System.StringComparison.OrdinalIgnoreCase) ? 0 : 1) && name.Length >= 6
				);
				if (near is not null)
					spc.ReportDiagnostic(Diagnostic.Create(File, where, name + ".cshtml", near + ".cshtml"));
				continue;
			}

			// in a folder that is no module's: a page by its right name, and a module's folder close by
			if (!Pages.Contains(name))
				continue;
			var owner = modules.Keys.FirstOrDefault(m => folder.Length >= 4 && m.Length >= 4 && Close(folder, m));
			if (owner is not null)
				spc.ReportDiagnostic(Diagnostic.Create(Folder, where, folder, name + ".cshtml", owner, modules[owner]));
		}
	}

	// a folder one or two edits from a module's, or the same name made singular or plural
	private static bool Close(string folder, string module) => Distance(folder, module) <= 2 || Distance(Stem(folder), Stem(module)) <= 1;

	private static string Stem(string name)
	{
		var low = name.ToLowerInvariant();
		if (low.EndsWith("ies", System.StringComparison.Ordinal))
			return low.Substring(0, low.Length - 3) + "y";
		if (new[] { "ses", "xes", "ches", "shes" }.Any(e => low.EndsWith(e, System.StringComparison.Ordinal)))
			return low.Substring(0, low.Length - 2);
		return low.EndsWith("s", System.StringComparison.Ordinal) ? low.Substring(0, low.Length - 1) : low;
	}

	// edits between two names, a swap of neighbours counting as one, and case ignored
	internal static int Distance(string a, string b)
	{
		a = a.ToLowerInvariant();
		b = b.ToLowerInvariant();
		var d = new int[a.Length + 1, b.Length + 1];
		for (var i = 0; i <= a.Length; i++)
			d[i, 0] = i;
		for (var j = 0; j <= b.Length; j++)
			d[0, j] = j;
		for (var i = 1; i <= a.Length; i++)
		{
			for (var j = 1; j <= b.Length; j++)
			{
				var cost = a[i - 1] == b[j - 1] ? 0 : 1;
				d[i, j] = System.Math.Min(System.Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
				if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
					d[i, j] = System.Math.Min(d[i, j], d[i - 2, j - 2] + 1);
			}
		}
		return d[a.Length, b.Length];
	}
}
