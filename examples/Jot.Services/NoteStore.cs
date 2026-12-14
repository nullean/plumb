using Jot.Domain;

namespace Jot.Services;

public interface IIdSource
{
	Guid NewId();
}

public sealed class RandomIdSource : IIdSource
{
	public Guid NewId() => Guid.CreateVersion7();
}

public interface INoteStore
{
	IReadOnlyList<Note> All();
	Note? Find(Guid id);
	void Save(Note note);
	bool Remove(Guid id);
}

/// <summary>In memory, in insertion order. A real app implements <see cref="INoteStore"/> over a database.</summary>
public sealed class InMemoryNoteStore : INoteStore
{
	private readonly Lock _gate = new();
	private readonly List<Note> _notes = [];

	public InMemoryNoteStore(IIdSource ids)
	{
		_notes.Add(new Note { Id = ids.NewId(), Title = "Read the brief twice", Body = "Then write down what is out of scope." });
		_notes.Add(new Note { Id = ids.NewId(), Title = "Sketch the routes" });
	}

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
