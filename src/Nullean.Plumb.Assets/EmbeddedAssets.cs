using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Nullean.Plumb.Assets;

// The framework's EmbeddedFileProvider turns folders into dots in resource names, which cannot be told apart again. The build names
// every resource "plumb-assets/<path>", so this looks them up as they are.
internal sealed class EmbeddedAssets : IFileProvider
{
	private const string Prefix = "plumb-assets/";

	private readonly Dictionary<string, IFileInfo> _files = [];

	public EmbeddedAssets(Assembly assembly)
	{
		// one time for every file, and the same in every replica of a build: it goes into Last-Modified and the ETag
		var built = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Nullean.Plumb.FrontendBuilt")?.Value;
		var modified = DateTimeOffset.TryParse(built, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.UnixEpoch;

		foreach (var resource in assembly.GetManifestResourceNames())
		{
			// on Windows the folders inside a resource name keep their backslashes
			var name = resource.Replace('\\', '/');
			if (name.StartsWith(Prefix, StringComparison.Ordinal))
				_files[name[Prefix.Length..]] = new Resource(assembly, resource, Path.GetFileName(name), modified);
		}
	}

	public bool IsEmpty => _files.Count == 0;

	public IFileInfo GetFileInfo(string subpath) => _files.GetValueOrDefault(subpath.TrimStart('/')) ?? new NotFoundFileInfo(subpath);

	public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

	public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

	private sealed class Resource(Assembly assembly, string resource, string name, DateTimeOffset modified) : IFileInfo
	{
		public bool Exists => true;
		public bool IsDirectory => false;
		public DateTimeOffset LastModified => modified;
		public string Name => name;
		public string? PhysicalPath => null;

		public long Length
		{
			get
			{
				using var stream = CreateReadStream();
				return stream.Length;
			}
		}

		public Stream CreateReadStream() => assembly.GetManifestResourceStream(resource)!;
	}
}

// what a browser may see: everything but the build's own bookkeeping, which names the source files
internal sealed class PublicAssets(IFileProvider inner) : IFileProvider
{
	public IFileInfo GetFileInfo(string subpath) =>
		subpath.TrimStart('/').StartsWith(".vite/", StringComparison.OrdinalIgnoreCase) ? new NotFoundFileInfo(subpath) : inner.GetFileInfo(subpath);

	public IDirectoryContents GetDirectoryContents(string subpath) => inner.GetDirectoryContents(subpath);

	public IChangeToken Watch(string filter) => inner.Watch(filter);
}
