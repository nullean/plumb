using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb.Html;

/// <summary>
/// A file a person attached to a record through its form. A property of this type is an <c>&lt;input type="file"&gt;</c>, and what the entity keeps is this: where the file
/// is (<see cref="Key"/>), not its bytes. Replacing the file leaves the old one where it is.
/// </summary>
/// <param name="Key">Names the file in the <see cref="IFileStore"/>; made by the store, so it cannot be made up by a form.</param>
/// <param name="FileName">What the person called it, as their browser sent it, reduced to a name with no path.</param>
/// <param name="ContentType">What the browser said it is. It is not trusted: the file is always served as a download.</param>
/// <param name="Length">The size in bytes.</param>
public sealed record StoredFile(string Key, string FileName, string ContentType, long Length);

/// <summary>
/// What a request did to files, so that the store ends up holding what the records say: files kept for a form that was refused are removed, and the files a successful
/// edit replaced are too.
/// </summary>
internal sealed class FileLedger
{
	public List<string> Kept { get; } = [];

	public List<string> Replaced { get; } = [];
}

/// <summary>A stored file and a stream to read it from.</summary>
public sealed record StoredFileContent(StoredFile File, Stream Content);

/// <summary>Where the files of forms are kept. <see cref="LocalFileStore"/> is a folder; a bucket or a database is another implementation.</summary>
public interface IFileStore
{
	/// <summary>Keeps what is read from <paramref name="content"/> and says where. The key is the store's own.</summary>
	ValueTask<StoredFile> SaveAsync(Stream content, string fileName, string contentType, CancellationToken cancellation);

	/// <summary>Removes the file with this key; nothing happens when there is none.</summary>
	ValueTask DeleteAsync(string key, CancellationToken cancellation);

	/// <summary>The file with this key, or null; the caller disposes the stream.</summary>
	ValueTask<StoredFileContent?> OpenAsync(string key, CancellationToken cancellation);
}

/// <summary>What <see cref="FilesRegistration.WithFiles"/> says about files.</summary>
public sealed class FileOptions
{
	/// <summary>The largest file a form takes, in bytes: bigger is a <c>413</c> and nothing is kept. 10 MB by default.</summary>
	public long MaxBytes { get; set; } = 10L * 1024 * 1024;

	/// <summary>Where <see cref="FilesRegistration.MapFiles"/> serves files, and so where a page links to them.</summary>
	public string RequestPath { get; set; } = "/files";
}

/// <summary>Files in a folder, each named by a random key, with what is known about it in a file beside it. Safe to share between requests.</summary>
public sealed partial class LocalFileStore : IFileStore
{
	private readonly string _folder;

	public LocalFileStore(string folder)
	{
		_folder = Path.GetFullPath(folder);
		_ = Directory.CreateDirectory(_folder);
	}

	[GeneratedRegex("^[0-9a-f]{32}$")]
	private static partial Regex Keys();

	public async ValueTask<StoredFile> SaveAsync(Stream content, string fileName, string contentType, CancellationToken cancellation)
	{
		var key = Guid.NewGuid().ToString("N");
		var name = Path.GetFileName(fileName.Replace('\\', '/'));
		var path = Path.Combine(_folder, key);
		long length;
		await using (var file = new FileStream(path + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None))
		{
			await content.CopyToAsync(file, cancellation).ConfigureAwait(false);
			length = file.Length;
		}
		var stored = new StoredFile(key, name.Length == 0 ? "file" : name, contentType, length);
		// what is known of it: two lines, so that a name with anything in it needs no escaping
		await File.WriteAllLinesAsync(
			path + ".meta",
			[stored.FileName.Replace('\r', ' ').Replace('\n', ' '), stored.ContentType.Replace('\r', ' ').Replace('\n', ' ')],
			cancellation
		).ConfigureAwait(false);
		File.Move(path + ".part", path);
		return stored;
	}

	public ValueTask DeleteAsync(string key, CancellationToken cancellation)
	{
		if (Keys().IsMatch(key))
		{
			File.Delete(Path.Combine(_folder, key));
			File.Delete(Path.Combine(_folder, key + ".meta"));
		}
		return ValueTask.CompletedTask;
	}

	public async ValueTask<StoredFileContent?> OpenAsync(string key, CancellationToken cancellation)
	{
		// the key is checked to be what this store makes: nothing that names a path gets this far
		if (!Keys().IsMatch(key) || !File.Exists(Path.Combine(_folder, key)))
			return null;
		var meta = await File.ReadAllLinesAsync(Path.Combine(_folder, key + ".meta"), cancellation).ConfigureAwait(false);
		var stream = new FileStream(Path.Combine(_folder, key), FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
		return new StoredFileContent(
			new StoredFile(key, meta.ElementAtOrDefault(0) ?? "file", meta.ElementAtOrDefault(1) ?? "application/octet-stream", stream.Length),
			stream
		);
	}
}

/// <summary>A posted form with the files that were kept: what <see cref="FormReader.File"/> believes, because no text field can put one here.</summary>
internal sealed class StoredForm(Dictionary<string, StringValues> fields, IFormFileCollection files, Dictionary<string, StoredFile> saved) : FormCollection(
	fields,
	files
)
{
	public Dictionary<string, StoredFile> Saved => saved;
}

/// <summary>Where a page links to a file: the request's path base and the path files are served at, for the length of a write.</summary>
internal static class FileLinks
{
	private static readonly AsyncLocal<string?> Current = new();

	public static string? Root => Current.Value;

	public static IDisposable Enter(HttpContext context)
	{
		var before = Current.Value;
		Current.Value = context.RequestServices.GetService<FileOptions>() is { } options
			? context.Request.PathBase + (options.RequestPath == "/" ? "" : options.RequestPath)
			: null;
		return new Restore(before);
	}

	private sealed class Restore(string? before) : IDisposable
	{
		public void Dispose() => Current.Value = before;
	}
}

public static class FilesRegistration
{
	/// <summary>
	/// Lets a record have a file: a property of type <see cref="StoredFile"/> is a file input on its form, which posts as <c>multipart/form-data</c> with the
	/// antiforgery token as a field, and what is kept in the entity is where the file is. Files go in <paramref name="folder"/>; for somewhere else, register your own
	/// <see cref="IFileStore"/>. Call <see cref="MapFiles"/> to serve them.
	/// </summary>
	public static PlumbBuilder WithFiles(this PlumbBuilder builder, string folder, Action<FileOptions>? configure = null)
	{
		var options = new FileOptions();
		configure?.Invoke(options);
		if (options.MaxBytes <= 0)
			throw new ArgumentException("FileOptions.MaxBytes is more than zero.");
		if (!options.RequestPath.StartsWith('/') || (options.RequestPath.Length > 1 && options.RequestPath.EndsWith('/')))
			throw new ArgumentException("FileOptions.RequestPath starts with a slash and does not end with one.");
		_ = builder.Services.AddSingleton(options);
		builder.Services.TryAddSingleton<IFileStore>(new LocalFileStore(folder));
		return builder;
	}

	/// <summary>
	/// Serves the files of forms at <see cref="FileOptions.RequestPath"/><c>/{key}</c>, always as a download (<c>Content-Disposition: attachment</c>,
	/// <c>X-Content-Type-Options: nosniff</c>, and a policy that lets nothing run), because what a person uploaded is not to be trusted to be what it says. The address is
	/// a key nobody can guess and is open to whoever has it; add <c>.RequireAuthorization()</c> for more.
	/// </summary>
	public static IEndpointConventionBuilder MapFiles(this IEndpointRouteBuilder app)
	{
		var options = app.ServiceProvider.GetRequiredService<FileOptions>();
		return app.MapGet(options.RequestPath + "/{key}", async context =>
		{
			var store = context.RequestServices.GetRequiredService<IFileStore>();
			if (await store.OpenAsync((string?)context.Request.RouteValues["key"] ?? "", context.RequestAborted).ConfigureAwait(false) is not { } found)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			await using (found.Content.ConfigureAwait(false))
			{
				var response = context.Response;
				response.ContentType = "application/octet-stream";
				response.Headers.XContentTypeOptions = "nosniff";
				response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
				response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = found.File.FileName }.ToString();
				response.Headers.CacheControl = "private, max-age=3600";
				response.ContentLength = found.File.Length;
				await found.Content.CopyToAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
			}
		});
	}
}
