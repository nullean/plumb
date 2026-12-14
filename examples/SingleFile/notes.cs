// A whole Plumb app in one file: HTML and JSON on the same routes, picked by Accept, with the default pages.
//
//   dotnet run notes.cs -- --urls http://localhost:5080    then open http://localhost:5080
//
//   curl http://localhost:5080/notes -H 'Accept: application/json'
//   curl http://localhost:5080/notes -H 'Accept: application/json' -H 'Content-Type: application/json' -d '{"title":"Sketch the routes"}'

#:sdk Microsoft.NET.Sdk.Web
#:package Nullean.Plumb.Html@0.2.0
#:package Nullean.Entities@0.6.1
// one file has no use for namespaces
#:property NoWarn=$(NoWarn);CA1050

using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Html;
using Nullean.Entities;
using Nullean.Plumb;

var builder = WebApplication.CreateSlimBuilder(args);
// a file-based app publishes NativeAOT, so JSON needs generated metadata
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
// the notes live in the service, so there is one of it
builder.Services.AddSingleton<NoteService>();
builder.Services.AddModules().AddJson().AddHtml();
// goes in the <head> of every page
builder.Services.AddSingleton<IHeadContent, Styles>();

var app = builder.Build();
app.MapModules();
app.MapGet("/", () => Results.Redirect("/notes"));
app.Run();

public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Use(notes => notes.All());
		f.Show.Use((notes, id) => notes.Find(id));
		f.Create.Use((notes, note) => notes.Add(note));
		f.Update.Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Use((notes, id) => notes.Remove(id));
	}
}

[Constraints]
public sealed partial record Note
{
	public Guid Id { get; init; }

	[Required(ErrorMessage = "A note needs a title.")]
	[StringLength(80, ErrorMessage = "A title is at most 80 characters.")]
	public string Title { get; init; } = "";

	[StringLength(2000, ErrorMessage = "A body is at most 2000 characters.")]
	public string? Body { get; init; }
}

/// <summary>In memory. It knows nothing of HTTP.</summary>
public sealed class NoteService
{
	private readonly ConcurrentDictionary<Guid, Note> _notes = new();

	public NoteService() => Add(new Note { Title = "Read the brief twice" });

	// version 7 ids sort by when they were made
	public IReadOnlyList<Note> All() => [.. _notes.Values.OrderBy(n => n.Id)];

	public Note? Find(Guid id) => _notes.GetValueOrDefault(id);

	public Note Add(Note note)
	{
		var added = note with { Id = Guid.CreateVersion7() };
		_notes[added.Id] = added;
		return added;
	}

	public Note? Replace(Guid id, Note note)
	{
		if (!_notes.TryGetValue(id, out var current))
			return null;
		var replaced = note with { Id = id };
		return _notes.TryUpdate(id, replaced, current) ? replaced : null;
	}

	public bool Remove(Guid id) => _notes.TryRemove(id, out _);
}

/// <summary>The stylesheet of the default pages, inline: one file has nowhere else to serve it from.</summary>
internal sealed class Styles : IHeadContent
{
	private static readonly HtmlString Css = new(
		"""
		<style>
			:root { color-scheme: light dark; --line: light-dark(#d8d8de, #3a3a42); --accent: light-dark(#3b4cca, #9aa5ff); }
			body { font: 16px/1.5 system-ui, sans-serif; max-width: 42rem; margin: 3rem auto; padding: 0 16px; }
			a { color: var(--accent); }
			table { width: 100%; border-collapse: collapse; }
			th, td { text-align: left; padding: 0.5rem 0.75rem 0.5rem 0; border-bottom: 1px solid var(--line); }
			dt { font-weight: 600; }
			dd { margin: 0 0 1rem; white-space: pre-wrap; }
			label { display: block; font-weight: 600; }
			input[type='text'], textarea { display: block; width: 100%; box-sizing: border-box; font: inherit; padding: 0.4rem 0.6rem; border: 1px solid var(--line); border-radius: 6px; }
			button, .btn { font: inherit; padding: 0.3rem 0.9rem; border: 1px solid var(--accent); border-radius: 6px; background: transparent; color: var(--accent); text-decoration: none; cursor: pointer; }
			.btn { display: inline-block; }
			.btn-danger { --accent: light-dark(#a40000, #ff8a8a); }
			.actions { display: flex; gap: 0.75rem; flex-wrap: wrap; align-items: center; }
			.field-error { color: light-dark(#a40000, #ff8a8a); }
			.empty { opacity: 0.7; }
		</style>
		"""
	);

	public IHtmlContent Render(HttpContext context) => Css;
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(IReadOnlyList<Note>))]
internal sealed partial class AppJson : JsonSerializerContext;
