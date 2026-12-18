using Microsoft.Data.Sqlite;
using Nullean.Entities;
using Nullean.Plumb;

namespace Ledger.Web;

/// <summary>
/// The store of the module: plain ADO.NET over SQLite, which is what NativeAOT likes best (no reflection, no provider to discover). A connection is opened for each call,
/// which SQLite makes cheap, so the store is a singleton with nothing in it but where the file is. Every statement is parameterised; nothing is built from what a client sent.
/// </summary>
public sealed class EntryStore
{
	private readonly string _connection;

	public EntryStore(string file)
	{
		_connection = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
		// without it two writers at once can fail with "database is locked"; readers do not block the writer either. The mode is kept in the file
		Run("pragma journal_mode = wal");
		// a migration is a file of statements run in order; this one is the first and the only. For more, keep the number in `pragma user_version`
		// and run what is above it (or take a tool: DbUp, FluentMigrator).
		Run(
			"create table if not exists entries (id integer primary key autoincrement, title text not null, text text not null, version integer not null default 1)"
		);
	}

	public IReadOnlyList<Entry> All()
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = "select id, title, text, version from entries order by id";
		using var reader = command.ExecuteReader();
		var entries = new List<Entry>();
		while (reader.Read())
			entries.Add(Read(reader));
		return entries;
	}

	public Entry? Find(int id)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = "select id, title, text, version from entries where id = $id";
		_ = command.Parameters.AddWithValue("$id", id);
		using var reader = command.ExecuteReader();
		return reader.Read() ? Read(reader) : null;
	}

	public Entry Add(Entry entry)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = "insert into entries (title, text) values ($title, $text) returning id, title, text, version";
		_ = command.Parameters.AddWithValue("$title", entry.Title);
		_ = command.Parameters.AddWithValue("$text", entry.Text);
		using var reader = command.ExecuteReader();
		_ = reader.Read();
		return Read(reader);
	}

	/// <summary>
	/// Compares and writes in one statement, which is the only place a lost update can really be stopped: the module's own check of the version happens
	/// before this, and someone else can write in between. A conflict when the version was not the stored one, or the entry has just gone.
	/// </summary>
	public Result<Entry> Replace(int id, Entry entry, string? expected)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText =
			"update entries set title = $title, text = $text, version = version + 1 where id = $id and ($version is null or version = $version) returning id, title, text, version";
		_ = command.Parameters.AddWithValue("$id", id);
		_ = command.Parameters.AddWithValue("$title", entry.Title);
		_ = command.Parameters.AddWithValue("$text", entry.Text);
		_ = command.Parameters.AddWithValue("$version", int.TryParse(expected, out var version) ? version : DBNull.Value);
		using (var reader = command.ExecuteReader())
		{
			if (reader.Read())
				return new Result<Entry>.Ok(Read(reader));
		}
		// the module has just shown the entry to itself, so it is gone only when someone deleted it in between: that is a conflict too
		return new Result<Entry>.Fail(
			entry,
			[new Violation("Someone else changed this entry. Read it again, then make your change.") { ConstraintId = "conflict" }]
		);
	}

	public bool Remove(int id)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = "delete from entries where id = $id";
		_ = command.Parameters.AddWithValue("$id", id);
		return command.ExecuteNonQuery() > 0;
	}

	private SqliteConnection Open()
	{
		var db = new SqliteConnection(_connection);
		db.Open();
		return db;
	}

	private void Run(string sql)
	{
		using var db = Open();
		using var command = db.CreateCommand();
		command.CommandText = sql;
		_ = command.ExecuteNonQuery();
	}

	private static Entry Read(SqliteDataReader reader) =>
		new() { Id = reader.GetInt32(0), Title = reader.GetString(1), Text = reader.GetString(2), Version = reader.GetInt32(3) };
}
