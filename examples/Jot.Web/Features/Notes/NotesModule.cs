using Jot.Domain;
using Jot.Services;
using Nullean.Plumb;

namespace Jot.Web.Features.Notes;

/// <summary>Everything the notes slice does, in one place. Its pages are the default ones, apart from <c>ShowPage.cshtml</c> next to it.</summary>
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Query<NoteSearch>().Use((notes, search) => notes.Search(search.Q));
		f.Show.Use((notes, id) => notes.Find(id));
		f.Create.Use((notes, note) => notes.Add(note));
		f.Update.Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Use((notes, id) => notes.Remove(id));

		f.Action("archive").When(note => !note.Archived).Use((notes, id) => notes.Archive(id));
		f.Action<Rename>("rename").Use((notes, id, input) => notes.Rename(id, input.Title));
		f.CollectionAction("remove-archived").Use(notes => notes.RemoveArchived());

		// streams: the list as server-sent events, a note as a text file, and a text file into a note's checklist
		f.Events.Use((notes, cancellation) => notes.Watch(cancellation));
		f.Download("as-text").Use((notes, id) => notes.Find(id) is { } note ? AsText.From(note) : null);
		f
			.Upload("import")
			.MaxBytes(1_000_000)
			.UseAsync(async (notes, id, upload, cancellation) =>
			{
				var lines = new List<string>();
				await foreach (var file in upload.Files(cancellation))
				{
					using var reader = new StreamReader(file.Content);
					while (await reader.ReadLineAsync(cancellation) is { } line)
					{
						if (!string.IsNullOrWhiteSpace(line))
							lines.Add(line.Trim());
					}
				}
				return notes.Import(id, lines);
			});

		// anything that is not an operation on a note is an ordinary minimal API
		f.Routes(routes => routes.MapGet("/export", ExportNotes.Handle));
	}
}
