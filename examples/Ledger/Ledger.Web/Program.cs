using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Web;
using Nullean.Plumb;

var builder = WebApplication.CreateSlimBuilder(args);

// where the file is: Ledger:Database in configuration (an environment variable Ledger__Database, say), ledger.db beside the app otherwise.
// The store is a singleton: it holds a connection string, not a connection.
builder.Services.AddSingleton(provider => new EntryStore(provider.GetRequiredService<IConfiguration>()["Ledger:Database"] ?? "ledger.db"));
// tags are plain CRUD, so their store is not written: documents in a table of the same file
builder.Services.AddSingleton(
	provider => new SqliteStore<Tag, int>(
		provider.GetRequiredService<IConfiguration>()["Ledger:Database"] ?? "ledger.db",
		"tags",
		AppJson.Default.Tag,
		(tag, id) => tag with { Id = id }
	)
);
builder.Services.AddModules().AddJson(AppJson.Default);

var app = builder.Build();

app.MapModules();
app.MapGet("/", () => Results.Redirect("/entries"));

app.Run();

namespace Ledger.Web
{
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
	[JsonSerializable(typeof(Entry))]
	[JsonSerializable(typeof(Tag))]
	[JsonSerializable(typeof(IReadOnlyList<Tag>))]
	[JsonSerializable(typeof(IReadOnlyList<Entry>))]
	internal sealed partial class AppJson : JsonSerializerContext;

	/// <summary>So tests can start this host.</summary>
	public sealed class LedgerMarker;
}
