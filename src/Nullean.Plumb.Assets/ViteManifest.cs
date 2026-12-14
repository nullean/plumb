using System.Text.Json;
using Microsoft.Extensions.FileProviders;

namespace Nullean.Plumb.Assets;

internal sealed record Chunk(string File, string? Name, IReadOnlyList<string> Css, IReadOnlyList<string> Assets, IReadOnlyList<string> Imports);

// .vite/manifest.json, keyed by the source path. Read again when it changes, which is what vite build --watch does; the embedded one never does.
internal sealed class ViteManifest(IFileProvider files)
{
	private const string Path = ".vite/manifest.json";

	private readonly Lock _gate = new();
	private (DateTimeOffset Stamp, IReadOnlyDictionary<string, Chunk> Chunks)? _read;

	public IReadOnlyDictionary<string, Chunk> Chunks
	{
		get
		{
			lock (_gate)
			{
				var file = files.GetFileInfo(Path);
				if (!file.Exists)
					return _read?.Chunks ?? new Dictionary<string, Chunk>();
				if (_read is { } read && read.Stamp == file.LastModified)
					return read.Chunks;
				try
				{
					_read = (file.LastModified, Parse(file));
				}
				// caught halfway through being written: keep what was there, and read it again next time
				catch (Exception e) when (e is JsonException or IOException && _read is not null) { }
				return _read.Value.Chunks;
			}
		}
	}

	private static Dictionary<string, Chunk> Parse(IFileInfo file)
	{
		using var stream = file.CreateReadStream();
		using var document = JsonDocument.Parse(stream);
		var chunks = new Dictionary<string, Chunk>(StringComparer.Ordinal);
		foreach (var entry in document.RootElement.EnumerateObject())
		{
			var chunk = entry.Value;
			if (!chunk.TryGetProperty("file", out var emitted))
				continue;
			var name = chunk.TryGetProperty("name", out var n) ? n.GetString() : null;
			chunks[entry.Name] = new Chunk(emitted.GetString()!, name, Strings(chunk, "css"), Strings(chunk, "assets"), Strings(chunk, "imports"));
		}
		return chunks;
	}

	private static List<string> Strings(JsonElement chunk, string property) =>
		chunk.TryGetProperty(property, out var list) ? [.. list.EnumerateArray().Select(i => i.GetString()!)] : [];
}
