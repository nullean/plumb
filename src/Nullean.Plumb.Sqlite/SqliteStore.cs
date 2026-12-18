using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Nullean.Plumb;

/// <summary>
/// A store of entities in a SQLite file, each a JSON document in a table of its own (<c>id</c>, <c>json</c>), in the order they were added. It is the service of a module
/// that has nothing else to say about its data (<see cref="MemoryStoreExtensions.UseStore"/>), and when a module needs queries of its own, the place to start from: the
/// documents are there to read with SQLite's <c>json_extract</c>, and a module with another service reads and writes the same table.
/// </summary>
/// <remarks>
/// A connection is opened for each call, which SQLite makes cheap, so the store is a singleton that holds a connection string. Writers at once wait for each other: the
/// driver's default is to wait for a busy file, which the concurrency tests hold it to. Every statement is parameterised; the table name is the one thing written into SQL, and it is checked to be a plain name. It writes
/// with the <see cref="JsonTypeInfo{T}"/> it is given, which is how it stays free of reflection. It does not compare versions: a module that needs
/// a lost update refused writes its own statement, as <c>examples/Ledger</c> does.
/// </remarks>
/// <typeparam name="T">The entity.</typeparam>
/// <typeparam name="TId">Its id: <c>int</c> and <c>long</c> are counted by the database, a <c>Guid</c> is a version 7 and a <c>string</c> a Guid without dashes.</typeparam>
public sealed partial class SqliteStore<T, TId> : IEntityStore<T, TId> where T : class where TId : notnull
{
	private readonly string _connection;
	private readonly string _table;
	private readonly JsonTypeInfo<T> _json;
	private readonly Func<T, TId, T> _withId;
	private readonly bool _counted;

	/// <param name="file">The database file, made when it is not there. <c>:memory:</c> is a database of each connection, which is no store: use <see cref="MemoryStore{T, TId}"/>.</param>
	/// <param name="table">A name made of letters, digits and underscores; the table is made when it is not there.</param>
	/// <param name="json">How the entity is written: the source-generated <c>AppJson.Default.Note</c>.</param>
	/// <param name="withId">The entity with that id, which is how a record that was posted without one is given its own.</param>
	public SqliteStore(string file, string table, JsonTypeInfo<T> json, Func<T, TId, T> withId)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(file);
		if (file.Contains(":memory:", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException(
				"An in-memory SQLite database lives as long as its connection, and a connection is opened for each call: use MemoryStore.",
				nameof(file)
			);
		if (!Name().IsMatch(table))
			throw new ArgumentException($"'{table}' is not a plain table name (letters, digits and underscores, not starting with a digit).", nameof(table));
		if (typeof(TId) != typeof(int) && typeof(TId) != typeof(long) && typeof(TId) != typeof(Guid) && typeof(TId) != typeof(string))
			throw new ArgumentException($"A SqliteStore has ids of int, long, Guid or string, not {typeof(TId).Name}.");
		(_table, _json, _withId) = (table, json, withId);
		_counted = typeof(TId) == typeof(int) || typeof(TId) == typeof(long);
		_connection = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
		Execute($"create table if not exists {_table} (id {(_counted ? "integer primary key autoincrement" : "text primary key")}, json text not null)");
	}

	[GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
	private static partial Regex Name();

	public IReadOnlyList<T> All()
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = $"select json from {_table} order by rowid";
		using var reader = command.ExecuteReader();
		var items = new List<T>();
		while (reader.Read())
			items.Add(Read(reader.GetString(0)));
		return items;
	}

	public T? Find(TId id)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = $"select json from {_table} where id = $id";
		_ = command.Parameters.AddWithValue("$id", Key(id));
		return command.ExecuteScalar() is string json ? Read(json) : null;
	}

	/// <summary>Adds it with an id of the store's making, whatever it came with, and returns what was stored.</summary>
	public T Add(T item)
	{
		using var db = Open();
		if (!_counted)
		{
			var made = typeof(TId) == typeof(Guid) ? (TId)(object)Guid.CreateVersion7() : (TId)(object)Guid.NewGuid().ToString("N");
			var added = _withId(item, made);
			using var insert = db.CreateCommand();
			insert.CommandText = $"insert into {_table} (id, json) values ($id, $json)";
			_ = insert.Parameters.AddWithValue("$id", Key(made));
			_ = insert.Parameters.AddWithValue("$json", Write(added));
			_ = insert.ExecuteNonQuery();
			return added;
		}
		// the database counts, and the document says what it counted: both in one transaction, so nobody reads the one without the other
		using var transaction = db.BeginTransaction();
		using var reserve = db.CreateCommand();
		reserve.Transaction = transaction;
		reserve.CommandText = $"insert into {_table} (json) values ($json) returning id";
		_ = reserve.Parameters.AddWithValue("$json", Write(item));
		var number = Convert.ToInt64(reserve.ExecuteScalar(), CultureInfo.InvariantCulture);
		var counted = _withId(item, typeof(TId) == typeof(int) ? (TId)(object)checked((int)number) : (TId)(object)number);
		using var update = db.CreateCommand();
		update.Transaction = transaction;
		update.CommandText = $"update {_table} set json = $json where id = $id";
		_ = update.Parameters.AddWithValue("$json", Write(counted));
		_ = update.Parameters.AddWithValue("$id", number);
		_ = update.ExecuteNonQuery();
		transaction.Commit();
		return counted;
	}

	/// <summary>Replaces what has this id, keeping the id; null when nothing does.</summary>
	public T? Replace(TId id, T item)
	{
		var kept = _withId(item, id);
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = $"update {_table} set json = $json where id = $id";
		_ = command.Parameters.AddWithValue("$json", Write(kept));
		_ = command.Parameters.AddWithValue("$id", Key(id));
		return command.ExecuteNonQuery() > 0 ? kept : null;
	}

	public bool Remove(TId id)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = $"delete from {_table} where id = $id";
		_ = command.Parameters.AddWithValue("$id", Key(id));
		return command.ExecuteNonQuery() > 0;
	}

	// ids are text in the table unless they are counted
	private object Key(TId id) => _counted ? Convert.ToInt64(id, CultureInfo.InvariantCulture) : id.ToString()!;

	private string Write(T item) => System.Text.Json.JsonSerializer.Serialize(item, _json);

	private T Read(string json) =>
		System.Text.Json.JsonSerializer.Deserialize(json, _json) ?? throw new InvalidOperationException($"A document of {_table} is null.");

	private SqliteConnection Open()
	{
		var db = new SqliteConnection(_connection);
		db.Open();
		return db;
	}

	private void Execute(string sql)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = sql;
		_ = command.ExecuteNonQuery();
	}
}
