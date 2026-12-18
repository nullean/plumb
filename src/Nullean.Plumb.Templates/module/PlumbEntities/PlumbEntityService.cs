using Nullean.Plumb;

namespace PlumbNamespace.PlumbEntities;

/// <summary>
/// What can be done with PlumbEntities. It knows nothing of HTTP: the module says which of these answers which route. A service is made for each request, so what is kept
/// lives in <see cref="PlumbEntityStore"/>, which the app registers once: <c>builder.Services.AddSingleton&lt;PlumbEntityStore&gt;();</c>. Replace the store with your database.
/// </summary>
public sealed class PlumbEntityService(PlumbEntityStore store)
{
	private readonly Lock _gate = store.Gate;
	private readonly List<PlumbEntity> _items = store.Items;

	public IReadOnlyList<PlumbEntity> All()
	{
		lock (_gate)
			return [.. _items];
	}

	public PlumbEntity? Find(PlumbId id)
	{
		lock (_gate)
			return _items.Find(i => i.Id == id);
	}

	public PlumbEntity Add(PlumbEntity item)
	{
		lock (_gate)
		{
#if (idIsGuid)
			var added = item with { Id = Guid.CreateVersion7() };
#elif (idIsInt)
			var added = item with { Id = _items.Count == 0 ? 1 : _items.Max(i => i.Id) + 1 };
#else
			var added = item with { Id = Guid.CreateVersion7().ToString("N") };
#endif
			_items.Add(added);
			return added;
		}
	}

	public PlumbEntity? Replace(PlumbId id, PlumbEntity item)
	{
		lock (_gate)
		{
			var index = _items.FindIndex(i => i.Id == id);
			if (index < 0)
				return null;
			return _items[index] = item with { Id = id };
		}
	}

	public bool Remove(PlumbId id)
	{
		lock (_gate)
			return _items.RemoveAll(i => i.Id == id) > 0;
	}
}

/// <summary>In memory, in insertion order, for the first day of the app.</summary>
public sealed class PlumbEntityStore
{
	internal Lock Gate { get; } = new();
	internal List<PlumbEntity> Items { get; } = [];
}
