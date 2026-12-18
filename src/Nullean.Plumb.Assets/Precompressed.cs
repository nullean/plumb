using System.Collections.Concurrent;
using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb.Assets;

/// <summary>
/// A file that never changes (its name carries the hash of a build) and is text is compressed once, as small as it goes, and kept: the cost
/// is paid by the first request for it, not every one. Brotli when the browser takes it, gzip otherwise, with <c>Vary: Accept-Encoding</c>.
/// </summary>
internal sealed class Precompressed(FrontendFiles files)
{
	private static readonly FileExtensionContentTypeProvider Types = new();

	private static bool IsText(string extension) =>
		extension.ToLowerInvariant() is ".js" or ".mjs" or ".css" or ".html" or ".svg" or ".json" or ".map" or ".txt" or ".xml" or ".wasm";

	private readonly ConcurrentDictionary<(string Path, string Encoding), byte[]> _kept = new();

	/// <summary>Answers the request when it is for such a file and the browser takes a compressed one; false when the static files should.</summary>
	public async Task<bool> TryServe(HttpContext context)
	{
		var request = context.Request;
		var head = HttpMethods.IsHead(request.Method);
		if (
			!(HttpMethods.IsGet(request.Method) || head) || request.Headers.ContainsKey(HeaderNames.Range) || request.Headers.ContainsKey(
				HeaderNames.IfNoneMatch
			)
		)
			return false;
		if (!request.Path.StartsWithSegments(files.Options.RequestPath, out var rest) || rest.Value is not { Length: > 1 } path)
			return false;
		var extension = Path.GetExtension(path);
		if (!IsText(extension) || !Types.TryGetContentType(path, out var type))
			return false;
		var file = files.Public.GetFileInfo(path);
		// what is on disk changes under the developer; only what is embedded never does
		if (!file.Exists || file.PhysicalPath is not null || files.CacheControl(request.Path, file) is not "public, max-age=31536000, immutable")
			return false;
		var encoding = Choose(request.Headers.AcceptEncoding);
		if (encoding is null)
			return false;

		var bytes = _kept.GetOrAdd((path, encoding), key => Compress(file, key.Encoding));
		var response = context.Response;
		response.ContentType = type.StartsWith("text/", StringComparison.Ordinal) ? type + "; charset=utf-8" : type;
		response.Headers.ContentEncoding = encoding;
		response.Headers.Vary = HeaderNames.AcceptEncoding;
		response.Headers.CacheControl = "public, max-age=31536000, immutable";
		response.ContentLength = bytes.Length;
		if (!head)
			await response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
		return true;
	}

	/// <summary>Brotli over gzip, and neither when the browser says no to both. <c>br;q=0</c> is a no.</summary>
	internal static string? Choose(IReadOnlyList<string?> header)
	{
		var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (StringWithQualityHeaderValue.TryParseList([.. header.Where(h => h is not null).Select(h => h!)], out var parsed))
		{
			foreach (var item in parsed)
				_ = (item.Quality is 0 ? refused : taken).Add(item.Value.Value ?? "");
		}
		return taken.Contains("br") && !refused.Contains("br") ? "br" : taken.Contains("gzip") && !refused.Contains("gzip") ? "gzip" : null;
	}

	private static byte[] Compress(IFileInfo file, string encoding)
	{
		using var input = file.CreateReadStream();
		using var output = new MemoryStream();
		using (Stream compressor = encoding == "br"
			? new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true)
			: new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
			input.CopyTo(compressor);
		return output.ToArray();
	}
}
