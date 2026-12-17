using System.Text.Json;
using System.Text.Json.Serialization;
using PlumbApp.Domain;
using PlumbApp.Services;
using PlumbApp.Web;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddOpenApi();
// it holds the notes in memory, so there is one of it; AddModules() registers everything else
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>();
builder.Services.AddModules().AddJson().AddHtml().AddSecurityHeaders();

var app = builder.Build();

app.MapModules();
app.MapOpenApi();

app.Run();

// for the tests project, which starts the app from this file
public partial class Program;

namespace PlumbApp.Web
{
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
	[JsonSerializable(typeof(Note))]
	[JsonSerializable(typeof(IReadOnlyList<Note>))]
	internal sealed partial class AppJson : JsonSerializerContext;
}
