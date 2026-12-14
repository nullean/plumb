using Nullean.Plumb;
using PlumbApp.Domain;
using PlumbApp.Services;

namespace PlumbApp.Web.Features.Notes;

/// <summary>Everything the notes slice does, in one place. Its pages are the default ones, apart from <c>ShowPage.cshtml</c> next to it.</summary>
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Use(notes => notes.All());
		f.Show.Use((notes, id) => notes.Find(id));
		f.Create.Use((notes, note) => notes.Add(note));
		f.Update.Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Use((notes, id) => notes.Remove(id));

		f.Action("archive").When(note => !note.Archived).Use((notes, id) => notes.Archive(id));
	}
}
