using System.ComponentModel;
using System.Reflection;
using Microsoft.AspNetCore.StaticFiles;

namespace Nullean.Plumb.Assets;

/// <summary>
/// A file built into the assembly. List it as <c>&lt;PlumbStatic Include="notes.css" /&gt;</c> and read it as <c>Static.NotesCss</c>.
/// </summary>
public sealed class StaticFile
{
	private static readonly FileExtensionContentTypeProvider Types = new();

	private readonly Assembly _assembly;
	private string? _text;

	/// <summary>Called by the generated <c>Static</c> class.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public StaticFile(Assembly assembly, string path)
	{
		_assembly = assembly;
		Path = path;
		ContentType = Types.TryGetContentType(path, out var type) ? type : "application/octet-stream";
	}

	/// <summary>Where the file is in its project, with forward slashes: <c>images/logo.png</c>.</summary>
	public string Path { get; }

	/// <summary>What the extension says the file is.</summary>
	public string ContentType { get; }

	/// <summary>The bytes. A new stream on every call, for the caller to dispose.</summary>
	public Stream OpenRead() =>
		_assembly.GetManifestResourceStream("plumb-static/" + Path) ??
			throw new InvalidOperationException($"'{Path}' is not embedded in {_assembly.GetName().Name}.");

	/// <summary>The file as text, read once and kept.</summary>
	public string ReadString()
	{
		if (_text is { } text)
			return text;
		using var reader = new StreamReader(OpenRead());
		return _text = reader.ReadToEnd();
	}
}
