using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb.Assets;

// where the frontend comes from: the assembly, and in Development the build's output folder ahead of it, or Vite's dev server
internal sealed class FrontendFiles
{
	private readonly HashedNames _hashed;
	private readonly FileExtensionContentTypeProvider _types = new();

	public FrontendFiles(AssetOptions options, IHostEnvironment environment, IConfiguration configuration)
	{
		Options = options;
		// by name rather than the entry assembly, which in a test is the test runner
		Assembly = options.Assembly ?? Assembly.Load(new AssemblyName(environment.ApplicationName));
		var embedded = new EmbeddedAssets(Assembly);
		if (embedded.IsEmpty)
			throw new InvalidOperationException(
				$"No frontend is embedded in {Assembly.GetName().Name}. Set PlumbFrontendRoot in its project, or AssetOptions.Assembly to the one that does."
			);
		_hashed = new HashedNames(new ViteManifest(embedded).Chunks);

		IFileProvider files = embedded;
		if (environment.IsDevelopment())
		{
			DevServer = options.DevServer ?? (configuration["Assets:DevServer"] is { Length: > 0 } url ? new Uri(url) : null);
			var folder = options.OutputFolder ?? Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(
				a => a.Key == "Nullean.Plumb.FrontendOutput"
			)?.Value;
			if (folder is not null && Directory.Exists(folder))
			{
				// the default filters hide ".vite", where the manifest is
				OnDisk = new PhysicalFileProvider(Path.GetFullPath(folder), ExclusionFilters.None);
				files = new CompositeFileProvider(OnDisk, embedded);
			}
		}
		Public = new PublicAssets(files);
		Manifest = new ViteManifest(files);
	}

	public AssetOptions Options { get; }

	public Assembly Assembly { get; }

	public IFileProvider Public { get; }

	public IFileProvider? OnDisk { get; }

	public Uri? DevServer { get; }

	public ViteManifest Manifest { get; }

	/// <summary>A page reloads itself when the output folder changes; the dev server does that on its own.</summary>
	public bool Refreshes => OnDisk is not null && DevServer is null;

	public string Prefix => Options.RequestPath.Value?.TrimEnd('/') ?? "";

	/// <summary>A file of the build as a page links to it.</summary>
	public string Url(HttpContext context, string path) => $"{context.Request.PathBase.Value}{Prefix}/{path}";

	// changes with every build into the folder; null while there is nothing to see
	public string? DiskStamp()
	{
		if (OnDisk is null)
			return null;
		var file = OnDisk.GetFileInfo(".vite/manifest.json");
		if (!file.Exists)
			file = OnDisk.GetFileInfo("index.html");
		return file.Exists ? file.LastModified.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
	}

	// whether the request is for a file that the static file middleware will serve
	public bool Has(HttpRequest request) =>
		(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && request.Path.StartsWithSegments(
			Options.RequestPath,
			out var rest
		) && rest.HasValue && _types.TryGetContentType(rest.Value, out _) && Public.GetFileInfo(rest.Value).Exists;

	public string CacheControl(PathString request, IFileInfo file)
	{
		_ = request.StartsWithSegments(Options.RequestPath, out var rest);
		var path = rest.Value?.TrimStart('/') ?? file.Name;
		// what is on disk changes under the developer, hash or not
		return file.PhysicalPath is null && (Options.Immutable ?? _hashed.Contains)(path) ? "public, max-age=31536000, immutable" : "no-cache";
	}
}
