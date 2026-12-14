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

	/// <summary>Paths <c>MapSpa</c> never answers with <c>index.html</c>, so an unknown API route stays a 404.</summary>
	public IList<PathString> SpaExcludes { get; } = ["/api"];
}
