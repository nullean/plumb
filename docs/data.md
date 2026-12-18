# Data access

A module's store is an ordinary class: `Module<T, TId, TService>` calls it for each operation, and nothing in Plumb knows what is behind it. `examples/Ledger` is that class over
a real database: plain ADO.NET over SQLite, published NativeAOT, and started and exercised in CI like the other examples.

```csharp
public sealed class EntriesModule : Module<Entry, int, EntryStore>
{
	protected override void Configure(ModuleBuilder<Entry, int, EntryStore> f)
	{
		f.Version(e => e.Version);
		f.List.Use(s => s.All());
		f.Show.Use((s, id) => s.Find(id));
		f.Create.Use((s, entry) => s.Add(entry));
		f.Update.UseResult((s, id, entry, request) => s.Replace(id, entry, request.ExpectedVersion));
		f.Delete.Use((s, id) => s.Remove(id));
	}
}

builder.Services.AddSingleton(provider => new EntryStore(provider.GetRequiredService<IConfiguration>()["Ledger:Database"] ?? "ledger.db"));
```

What the example shows, and why:

- **A connection for each call, a singleton store.** SQLite opens a file cheaply, so the store holds a connection string and nothing else, which makes it safe to share. For a server
  database (Npgsql, SqlClient) take the data source from DI instead and let its pool do the work.
- **Parameters, always.** Every statement uses `$name` parameters; a test saves `x'); drop table entries; --` as a title and reads it back as text.
- **The version is the database's.** `f.Version(e => e.Version)` makes the column the ETag. `Replace` compares and writes in one statement
  (`update … set version = version + 1 where id = $id and version = $expected returning …`), because the module's own check happens before the write and a second writer can get in
  between. A test sends twelve writers with the same version at once and expects exactly one `200`; the rest are `412` (the module saw it) or `409` (only the statement could tell).
  Deleting is checked by the module only, not by the statement.
- **The schema is made at start**, with `create table if not exists`. A real app keeps a number in `pragma user_version` (or the migrations table of DbUp or FluentMigrator) and
  runs what is above it; Plumb has no opinion.
- **Write-ahead logging** (`pragma journal_mode = wal`) lets writers at once wait for each other; without it the concurrency tests fail with `database is locked` on some runs.
- **NativeAOT** needs no reflection, which is why the example does not use an ORM. `Microsoft.Data.Sqlite` brings its own `e_sqlite3`, which has a known advisory
  (GHSA-2m69-gcr7-jv3q), so the project references the patched `SQLitePCLRaw.lib.e_sqlite3` directly; the native library is published next to the binary.

Tests start the app with the store pointed at a temporary file, with `PlumbHost.ForApp<LedgerMarker>(services => services.AddSingleton(new EntryStore(file)))`, or swap in
`MemoryStore` when the database is not what is being tested (see [modules](modules.md)).

## A store for plain CRUD: `Nullean.Plumb.Sqlite`

When a module has nothing else to say about its data, you do not have to write the store. `SqliteStore<T, TId>` keeps each entity as a JSON document in a table of a SQLite
file, written with the serializer the app already has, so there is still no reflection and it publishes NativeAOT:

```csharp
builder.Services.AddSingleton(new SqliteStore<Note, int>("notes.db", "notes", AppJson.Default.Note, (n, id) => n with { Id = id }));

public sealed class NotesModule : Module<Note, int, SqliteStore<Note, int>>
{
	protected override void Configure(ModuleBuilder<Note, int, SqliteStore<Note, int>> f) => f.UseStore();   // list, show, create, update, delete
}
```

`UseStore()` is what `UseMemoryStore()` is, over any `IEntityStore<T, TId>`, so a module written against `MemoryStore` on the first day moves to the file by changing its
service type. Ids of `int` and `long` are counted by the database and not reused after a delete; a `Guid` is a version 7 and a `string` a Guid without dashes. The table is made
when it is not there, and its name must be plain (letters, digits, underscores): it is the one thing written into SQL, and anything else is refused. Every value is a parameter.

What it is not: there is no query other than "all", no index on a property, and no version compare, so a module that needs a lost update refused writes its own statement, as above.
The documents are plain JSON in a `json` column, so `json_extract(json, '$.name')` reads them from a service of your own over the same file. It is one file for one instance.

## Other databases

Not tried here, so not claimed: Postgres through Npgsql, and EF Core or Marten as the store. Nothing about the module changes (the store is the same four or five methods); what
changes is whether the library trims and publishes NativeAOT cleanly, which is the library's to say. If one does not, keep the module and put the query in a hand-written store like this one.
