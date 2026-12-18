namespace Nullean.Plumb;

/// <summary>
/// What a module needs of a store that has nothing else to say about its data: <see cref="MemoryStoreExtensions.UseStore"/> declares list, show, create, update and
/// delete over it. <see cref="MemoryStore{T, TId}"/> is one; <c>Nullean.Plumb.Sqlite</c> has another.
/// </summary>
public interface IEntityStore<T, TId> where T : class where TId : notnull
{
	IReadOnlyList<T> All();

	T? Find(TId id);

	/// <summary>Adds it with an id of the store's making, whatever it came with, and returns what was stored.</summary>
	T Add(T item);

	/// <summary>Replaces what has this id, keeping the id; null when nothing does.</summary>
	T? Replace(TId id, T item);

	bool Remove(TId id);
}

/// <summary>
/// A store in memory, in insertion order, for the first day of an app and for tests: it is the service of a module that has nothing else to say about
/// its data. Register it as a singleton (<c>services.AddSingleton(new MemoryStore&lt;Note, int&gt;(n =&gt; n.Id, (n, id) =&gt; n with { Id = id }))</c>) and
/// declare the module with <see cref="MemoryStoreExtensions.UseMemoryStore"/>; when the data moves to a database, give the module a service of its own.
/// </summary>
/// <remarks>It is safe to share between requests. Nothing is kept past the process.</remarks>
/// <typeparam name="T">The entity.</typeparam>
/// <typeparam name="TId">Its id: <c>int</c> and <c>long</c> count up from the largest seed, a <c>Guid</c> is a version 7 and a <c>string</c> a Guid without dashes. Any other asks for <c>newId</c>.</typeparam>
public sealed class MemoryStore<T, TId> : IEntityStore<T, TId> where T : class where TId : notnull
{
	private readonly Lock _gate = new();
	private readonly List<T> _items = [];
	private readonly Func<T, TId> _id;
	private readonly Func<T, TId, T> _withId;
	private readonly Func<TId>? _newId;
	private long _last;

	/// <param name="id">Reads the id of an entity.</param>
	/// <param name="withId">The entity with that id, which is how a record that was posted without one is given its own.</param>
	/// <param name="newId">Makes an id for a type that has no way of counting; the number types, <c>Guid</c> and <c>string</c> need none.</param>
	public MemoryStore(Func<T, TId> id, Func<T, TId, T> withId, Func<TId>? newId = null)
	{
		(_id, _withId, _newId) = (id, withId, newId);
		if (newId is null && typeof(TId) != typeof(int) && typeof(TId) != typeof(long) && typeof(TId) != typeof(Guid) && typeof(TId) != typeof(string))
			throw new ArgumentException($"There is no way to make an id of {typeof(TId).Name}: say how in newId.", nameof(newId));
	}

	/// <summary>Starts the store with these, in this order, keeping the ids they have.</summary>
	public MemoryStore<T, TId> Seed(params IEnumerable<T> items)
	{
		lock (_gate)
		{
			foreach (var item in items)
			{
				var id = _id(item);
				if (_items.Exists(i => Same(_id(i), id)))
					throw new ArgumentException($"Two seeds have the id {id}.", nameof(items));
				_items.Add(item);
				if (id is int whole)
					_last = Math.Max(_last, whole);
				else if (id is long wide)
					_last = Math.Max(_last, wide);
			}
		}
		return this;
	}

	public IReadOnlyList<T> All()
	{
		lock (_gate)
			return [.. _items];
	}

	public T? Find(TId id)
	{
		lock (_gate)
			return _items.Find(i => Same(_id(i), id));
	}

	/// <summary>Adds it with an id of the store's making, whatever it came with, and returns what was stored.</summary>
	public T Add(T item)
	{
		lock (_gate)
		{
			var added = _withId(item, NewId());
			_items.Add(added);
			return added;
		}
	}

	/// <summary>Replaces what has this id, keeping the id; null when nothing does.</summary>
	public T? Replace(TId id, T item)
	{
		lock (_gate)
		{
			var at = _items.FindIndex(i => Same(_id(i), id));
			return at < 0 ? null : _items[at] = _withId(item, id);
		}
	}

	public bool Remove(TId id)
	{
		lock (_gate)
			return _items.RemoveAll(i => Same(_id(i), id)) > 0;
	}

	private static bool Same(TId a, TId b) => EqualityComparer<TId>.Default.Equals(a, b);

	private TId NewId()
	{
		if (_newId is not null)
			return _newId();
		if (typeof(TId) == typeof(int))
			return (TId)(object)checked((int)++_last);
		if (typeof(TId) == typeof(long))
			return (TId)(object)++_last;
		if (typeof(TId) == typeof(Guid))
			return (TId)(object)Guid.CreateVersion7();
		return (TId)(object)Guid.NewGuid().ToString("N");
	}
}

public static class MemoryStoreExtensions
{
	/// <summary>
	/// Declares list, show, create, update and delete over a <see cref="MemoryStore{T, TId}"/>, so a module with plain CRUD is its entity and one line.
	/// Anything declared after it is added to, or replaces, these: <c>f.Update.When(...)</c>, an action, a policy.
	/// </summary>
	public static void UseMemoryStore<T, TId>(this ModuleBuilder<T, TId, MemoryStore<T, TId>> f) where T : class where TId : notnull => f.UseStore();

	/// <summary>As <see cref="UseMemoryStore"/>, over any <see cref="IEntityStore{T, TId}"/> that is the module's service.</summary>
	public static void UseStore<T, TId, TStore>(
		this ModuleBuilder<T, TId, TStore> f
	) where T : class where TId : notnull where TStore : class, IEntityStore<T, TId>
	{
		_ = f.List.Use(s => s.All());
		_ = f.Show.Use((s, id) => s.Find(id));
		_ = f.Create.Use((s, item) => s.Add(item));
		_ = f.Update.Use((s, id, item) => s.Replace(id, item));
		_ = f.Delete.Use((s, id) => s.Remove(id));
	}
}
