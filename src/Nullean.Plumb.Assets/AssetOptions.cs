using System.Reflection;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Assets;

/// <summary>Where the embedded frontend is and how it is served.</summary>
public sealed class AssetOptions
{
	/// <summary>The assembly the frontend was embedded in: the application's, unless a library holds it.</summary>
	public Assembly? Assembly { get; set; }

	/// <summary>The path the files are served under, the root by default. Vite's <c>base</c> has to agree.</summary>
	public PathString RequestPath { get; set; }

	/// <summary>
	/// Says from its path (<c>assets/main-BkH3sdQa.js</c>) whether a file never changes, so a browser may keep it for a year. By default a file
	/// whose name carries the hash of a build.
	/// </summary>
	public Func<string, bool>? Immutable { get; set; }

	/// <summary>
	/// The entry points every HTML page loads, as Vite's manifest names them: <c>a.Entry("src/main.ts")</c>. A single-page app has its own
	/// <c>index.html</c> and needs none.
	/// </summary>
	public AssetOptions Entry(string source)
	{
		Entries.Add(source.TrimStart('/'));
		return this;
	}

	internal List<string> Entries { get; } = [];

	/// <summary>
	/// Vite's dev server, for hot reload of the entries: <c>http://localhost:5173</c>. Read from <c>Assets:DevServer</c> when not set here,
	/// and only honoured in Development.
	/// </summary>
	public Uri? DevServer { get; set; }

	/// <summary>
	/// The folder the frontend builds into, served ahead of the embedded files in Development so <c>vite build --watch</c> needs no restart.
	/// A Debug build records it; set it when that is not where the output is.
	/// </summary>
	public string? OutputFolder { get; set; }

	/// <summary>Paths <c>MapSpa</c> never answers with <c>index.html</c>, so an unknown API route stays a 404.</summary>
	public IList<PathString> SpaExcludes { get; } = ["/api"];
}
