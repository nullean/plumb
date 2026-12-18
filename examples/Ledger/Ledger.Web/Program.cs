using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Web;
using Nullean.Plumb;

var builder = WebApplication.CreateSlimBuilder(args);

// where the file is: Ledger:Database in configuration (an environment variable Ledger__Database, say), ledger.db beside the app otherwise.
// The store is a singleton: it holds a connection string, not a connection.
builder.Services.AddSingleton(provider => new EntryStore(provider.GetRequiredService<IConfiguration>()["Ledger:Database"] ?? "ledger.db"));
builder.Services.AddModules().AddJson(AppJson.Default);

var app = builder.Build();

app.MapModules();
app.MapGet("/", () => Results.Redirect("/entries"));

app.Run();

namespace Ledger.Web
{
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
	[JsonSerializable(typeof(Entry))]
	[JsonSerializable(typeof(IReadOnlyList<Entry>))]
	internal sealed partial class AppJson : JsonSerializerContext;

	/// <summary>So tests can start this host.</summary>
	public sealed class LedgerMarker;
}
