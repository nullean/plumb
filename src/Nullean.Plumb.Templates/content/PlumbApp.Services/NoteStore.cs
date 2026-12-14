using PlumbApp.Domain;

namespace PlumbApp.Services;

public interface INoteStore
{
	IReadOnlyList<Note> All();
	Note? Find(Guid id);
	void Save(Note note);
	bool Remove(Guid id);
}

/// <summary>In memory, in insertion order. Replace it with one over your database.</summary>
public sealed class InMemoryNoteStore : INoteStore
{
	private readonly Lock _gate = new();
	private readonly List<Note> _notes = [new Note { Id = Guid.CreateVersion7(), Title = "Read the brief twice" }];

	public IReadOnlyList<Note> All()
	{
		lock (_gate)
			return [.. _notes];
	}

	public Note? Find(Guid id)
	{
		lock (_gate)
			return _notes.Find(n => n.Id == id);
	}

	public void Save(Note note)
	{
		lock (_gate)
		{
			var index = _notes.FindIndex(n => n.Id == note.Id);
			if (index < 0)
				_notes.Add(note);
			else
				_notes[index] = note;
		}
	}

	public bool Remove(Guid id)
	{
		lock (_gate)
			return _notes.RemoveAll(n => n.Id == id) > 0;
	}
}
