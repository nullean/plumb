using Jot.Domain;
using Jot.Services;
using Jot.Web.Common;
using Nullean.Plumb;

namespace Jot.Web.Features.Notes;

/// <summary>Everything the notes slice does, in one place. Its pages are the default ones, apart from <c>ShowPage.cshtml</c> next to it.</summary>
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Query<NoteSearch>().Use((notes, search) => notes.Search(search.Q));
		// the request's cookies, headers and user are there for a call that asks for them
		f.Show.Use((notes, id, request) =>
		{
			var note = notes.Find(id);
			if (note is not null)
				LastRead.Remember(request.ResponseCookies, note.Id);
			return note;
		});
		f.Create.Use((notes, note, request) => notes.Add(note, NoteOwner.Id(request.User)));
		// Authorize asks the policy about the note itself, and pages leave out the buttons it would refuse
		f.Update.Authorize(NoteOwner.Policy).Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Authorize(NoteOwner.Policy).Use((notes, id) => notes.Remove(id));

		f.Action("archive").Authorize(NoteOwner.Policy).When(note => !note.Archived).Use((notes, id) => notes.Archive(id));
		f.Action<Rename>("rename").Authorize(NoteOwner.Policy).Use((notes, id, input) => notes.Rename(id, input.Title));
		f.CollectionAction("remove-archived").Use((notes, request) => notes.RemoveArchived(NoteOwner.Id(request.User)));

		// streams: the list as server-sent events, a note as a text file, and a text file into a note's checklist
		f.Events.Use((notes, cancellation) => notes.Watch(cancellation));
		f.Download("as-text").Use((notes, id) => notes.Find(id) is { } note ? AsText.From(note) : null);
		f
			.Upload("import")
			.Authorize(NoteOwner.Policy)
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
