using Jot.Domain;
using Jot.Services;
using Nullean.Plumb;

namespace Jot.Split.Modules.Notes;

[GenerateClient]
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Use(notes => notes.All());
		f.Show.Use((notes, id) => notes.Find(id));
		f.Create.Use((notes, note) => notes.Add(note));
		f.Update.Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Use((notes, id) => notes.Remove(id));

		f.Action("archive").Use((notes, id) => notes.Archive(id));
		f.Action<Rename>("rename").Use((notes, id, input) => notes.Rename(id, input.Title));
		f.CollectionAction("remove-archived").Use(notes => notes.RemoveArchived());
	}
}
