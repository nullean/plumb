using PlumbApp.Domain;

namespace PlumbApp.Services;

/// <summary>What can be done with notes. It knows nothing of HTTP: a module says which of these answers which route.</summary>
public sealed class NoteService(INoteStore store)
{
	public IReadOnlyList<Note> All() => store.All();

	public Note? Find(Guid id) => store.Find(id);

	public Note Add(Note note)
	{
		var added = note with { Id = Guid.CreateVersion7() };
		store.Save(added);
		return added;
	}

	public Note? Replace(Guid id, Note note)
	{
		if (store.Find(id) is null)
			return null;
		var replaced = note with { Id = id };
		store.Save(replaced);
		return replaced;
	}

	public bool Remove(Guid id) => store.Remove(id);

	public Note? Archive(Guid id) => store.Find(id) is { } note ? Replace(id, note with { Archived = true }) : null;
}
