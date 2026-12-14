using System.Text.Json;
using System.Text.Json.Serialization;
using Jot.Domain;
using Jot.Services;
using Jot.Web;
using Nullean.Plumb.Proxy;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddOpenApi();
// the store holds its notes in memory, so there is one of it; everything else AddModules() registers
// the store takes an id source, and what a singleton takes has to be a singleton too
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>();
builder.Services.AddModules().AddJson().AddHtml();
builder.Services.AddForwarding();

var app = builder.Build();

app.MapModules();
app.MapOpenApi();
// another Jot, under /remote, when one is configured: its cookies and ours stay apart
if (app.Configuration["Remote"] is { } remote)
	app.MapForward("/remote/{**rest}", remote);

app.Run();

namespace Jot.Web
{
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
	[JsonSerializable(typeof(Note))]
	[JsonSerializable(typeof(IReadOnlyList<Note>))]
	[JsonSerializable(typeof(Rename))]
	internal sealed partial class AppJson : JsonSerializerContext;

	/// <summary>So tests can start this host.</summary>
	public sealed class WebMarker;
}
