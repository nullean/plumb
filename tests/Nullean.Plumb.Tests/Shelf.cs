namespace Nullean.Plumb.Tests;

public sealed record Folio
{
	public int Id { get; init; }

	public string Title { get; init; } = "";
}

/// <summary>Counts how often it is asked, which is what a server cache is for.</summary>
public sealed class FolioStore
{
	private readonly Dictionary<int, Folio> _books = new() { [1] = new() { Id = 1, Title = "one" }, [2] = new() { Id = 2, Title = "two" } };

	public int Listed { get; private set; }

	public int Shown { get; private set; }

	public IReadOnlyList<Folio> All()
	{
		Listed++;
		return [.. _books.Values.OrderBy(b => b.Id)];
	}

	public Folio? Find(int id)
	{
		Shown++;
		return _books.GetValueOrDefault(id);
	}

	public Folio Add(Folio book) => _books[_books.Count + 1] = book with { Id = _books.Count + 1 };

	public Folio? Replace(int id, Folio book) => _books.ContainsKey(id) ? _books[id] = book with { Id = id } : null;

	public bool Remove(int id) => _books.Remove(id);

	public void Clear() => _books.Clear();
}

public sealed class FoliosModule : Module<Folio, int, FolioStore>
{
	protected override void Configure(ModuleBuilder<Folio, int, FolioStore> f)
	{
		f.List.Use(s => s.All()).Cache(TimeSpan.FromMinutes(5));
		f.Show.Use((s, id) => s.Find(id)).Cache(TimeSpan.FromMinutes(5));
		f.Create.Use((s, book) => s.Add(book));
		f.Update.Use((s, id, book) => s.Replace(id, book));
		f.Delete.Use((s, id) => s.Remove(id));
		f.CollectionAction("clear").Use((s, _) => s.Clear());
	}
}
