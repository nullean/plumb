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

		// anything that is not an operation on a note is an ordinary minimal API
		f.Routes(routes => routes.MapGet("/export", ExportNotes.Handle));
	}
}
