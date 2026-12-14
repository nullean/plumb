using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Assets;

// the <head> tags of the entries, as Vite's backend integration guide writes them
internal sealed class AssetTags(FrontendFiles files) : IHeadContent
{
	public const string Changes = "/_plumb/changes";

	public IHtmlContent Render(HttpContext context)
	{
		var html = new StringBuilder();
		if (files.DevServer is { } server)
			Served(html, server);
		else
			Built(html, context);
		if (files.Refreshes)
			_ = html.Append(Refresh(context));
		return new HtmlString(html.ToString());
	}

	/// <summary>Reloads the page when the server says the output folder changed, also across a restart.</summary>
	public string Refresh(HttpContext context) =>
		"<script>(()=>{let v;new EventSource(\"" + JavaScriptEncoder.Default.Encode(files.Url(context, Changes[1..])) +
			"\").onmessage=e=>{if(v&&v!==e.data)location.reload();v=e.data}})()</script>";

	// the dev server serves the sources themselves, under the same base as the built files
	private void Served(StringBuilder html, Uri server)
	{
		if (files.Options.Entries.Count == 0)
			return;
		var root = server.ToString().TrimEnd('/') + files.Prefix + "/";
		Script(html, root + "@vite/client");
		foreach (var entry in files.Options.Entries)
		{
			if (IsStyle(entry))
				Style(html, root + entry);
			else
				Script(html, root + entry);
		}
	}

	private void Built(StringBuilder html, HttpContext context)
	{
		if (files.Options.Entries.Count == 0)
			return;
		var chunks = files.Manifest.Chunks;
		var styles = new HashSet<string>(StringComparer.Ordinal);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var entry in files.Options.Entries)
		{
			var chunk = Find(chunks, entry);
			var imported = new List<Chunk>();
			Imports(chunks, chunk, seen, imported);

			foreach (var css in imported.Prepend(chunk).SelectMany(c => c.Css))
			{
				if (styles.Add(css))
					Style(html, files.Url(context, css));
			}
			if (IsStyle(chunk.File))
				Style(html, files.Url(context, chunk.File));
			else
				Script(html, files.Url(context, chunk.File));
			foreach (var shared in imported)
				_ = html.Append("<link rel=\"modulepreload\" href=\"").Append(Encode(files.Url(context, shared.File))).Append("\">");
		}
	}

	public static Chunk Find(IReadOnlyDictionary<string, Chunk> chunks, string entry) =>
		chunks.GetValueOrDefault(entry) ??
			throw new InvalidOperationException(
				$"'{entry}' is not in the frontend's .vite/manifest.json. It needs build.manifest in vite.config, and {entry} as an input. " +
					$"It has: {string.Join(", ", chunks.Keys.Order(StringComparer.Ordinal))}."
			);

	private static void Imports(IReadOnlyDictionary<string, Chunk> chunks, Chunk chunk, HashSet<string> seen, List<Chunk> into)
	{
		foreach (var key in chunk.Imports)
		{
			if (!seen.Add(key) || !chunks.TryGetValue(key, out var imported))
				continue;
			into.Add(imported);
			Imports(chunks, imported, seen, into);
		}
	}

	private static bool IsStyle(string path) => Path.GetExtension(path) is ".css" or ".scss" or ".sass" or ".less" or ".styl";

	private static void Script(StringBuilder html, string url) => _ = html.Append("<script type=\"module\" src=\"").Append(Encode(url)).Append("\"></script>");

	private static void Style(StringBuilder html, string url) => _ = html.Append("<link rel=\"stylesheet\" href=\"").Append(Encode(url)).Append("\">");

	private static string Encode(string value) => HtmlEncoder.Default.Encode(value);
}
