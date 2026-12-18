# Nullean.Plumb.Sqlite

A SQLite store for modules that have plain CRUD: each entity is a JSON document in a table, written with the app's own source-generated serializer, so there is no reflection
and it publishes NativeAOT.

```csharp
builder.Services.AddSingleton(new SqliteStore<Note, int>("notes.db", "notes", AppJson.Default.Note, (n, id) => n with { Id = id }));

public sealed class NotesModule : Module<Note, int, SqliteStore<Note, int>>
{
	protected override void Configure(ModuleBuilder<Note, int, SqliteStore<Note, int>> f) => f.UseStore();
}
```

See [the docs](../../docs/data.md).
