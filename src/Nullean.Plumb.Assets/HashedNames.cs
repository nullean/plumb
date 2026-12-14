using System.Text.RegularExpressions;

namespace Nullean.Plumb.Assets;

// Which files carry the hash of their content in their name. Wrongly saying yes leaves a browser with a stale file for a year, wrongly
// saying no costs a revalidation, so this errs towards no.
internal sealed partial class HashedNames
{
	private readonly HashSet<string> _emitted = [];

	public HashedNames(IReadOnlyDictionary<string, Chunk> manifest)
	{
		foreach (var chunk in manifest.Values)
		{
			// "styles.css" for the entry "styles" is a name the config fixed
			if (Path.GetFileNameWithoutExtension(chunk.File) != chunk.Name)
				Add(chunk.File);
			foreach (var path in chunk.Css.Concat(chunk.Assets))
				Add(path);
		}
	}

	// Vite's manifest says which files it wrote; it does not say whether the config put a hash in their names
	private void Add(string path)
	{
		if (ViteHash().IsMatch(path))
			_ = _emitted.Add(path);
	}

	public bool Contains(string path) => _emitted.Contains(path) || HexHash().IsMatch(path);

	// name-BkH3sdQa.js: eight base64url characters after a dash, at the end of the name
	[GeneratedRegex(@"-[A-Za-z0-9_-]{8}(\.[A-Za-z0-9]+)+$")]
	private static partial Regex ViteHash();

	// name.3f2a9c1b.js without a manifest to go by: hex, with both a digit and a letter so that dates and words do not pass
	[GeneratedRegex(@"[.-](?=[a-f]*[0-9])(?=[0-9]*[a-f])[0-9a-f]{8,}(\.[A-Za-z0-9]+)+$")]
	private static partial Regex HexHash();
}
