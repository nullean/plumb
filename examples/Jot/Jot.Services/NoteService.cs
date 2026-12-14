using System.Runtime.CompilerServices;
using Jot.Domain;

namespace Jot.Services;

/// <summary>What can be done with notes. It knows nothing of HTTP: a module says which of these answers which route.</summary>
public sealed class NoteService(INoteStore store, IIdSource ids)
{
	public IReadOnlyList<Note> All() => store.All();

	public IReadOnlyList<Note> Search(string? text) =>
		string.IsNullOrEmpty(text) ? All() : [.. All().Where(n => n.Title.Contains(text, StringComparison.OrdinalIgnoreCase))];

	public Note? Find(Guid id) => store.Find(id);

	/// <summary>Every note, one at a time. A real app yields changes as they happen.</summary>
	public async IAsyncEnumerable<Note> Watch([EnumeratorCancellation] CancellationToken cancellation)
	{
		foreach (var note in store.All())
		{
			cancellation.ThrowIfCancellationRequested();
			yield return note;
			await Task.Yield();
		}
	}

	/// <summary>A line of an imported file is an item of the checklist.</summary>
	public Note? Import(Guid id, IReadOnlyList<string> lines)
	{
		if (store.Find(id) is not { } note)
			return null;
		return Replace(id, note with { Checklist = [.. note.Checklist, .. lines.Select(line => new ChecklistItem { Text = line })] });
	}

	public Note Add(Note note, string? owner = null)
	{
		var added = note with { Id = ids.NewId(), Owner = owner };
		store.Save(added);
		return added;
	}

	public Note? Replace(Guid id, Note note)
	{
		if (store.Find(id) is not { } current)
			return null;
		var replaced = note with { Id = id, Owner = current.Owner };
		store.Save(replaced);
		return replaced;
	}

	public bool Remove(Guid id) => store.Remove(id);

	public Note? Archive(Guid id)
	{
		if (store.Find(id) is not { } note)
			return null;
		var archived = note with { Archived = true };
		store.Save(archived);
		return archived;
	}

	public Note? Rename(Guid id, string title) => store.Find(id) is { } note ? Replace(id, note with { Title = title }) : null;

	/// <summary>Removes the archived notes that <paramref name="user"/> may change.</summary>
	public void RemoveArchived(string? user = null)
	{
		foreach (var note in store.All().Where(n => n.Archived && n.MayBeChangedBy(user)))
			store.Remove(note.Id);
	}
}
