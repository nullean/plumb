using System.Text.Json;
using System.Text.Json.Serialization;
using Jot.Domain;
using Jot.Services;
using Jot.Web;
using Jot.Web.Common;
using Nullean.Plumb.Assets;
using Nullean.Plumb.Auth;
using Nullean.Plumb.Html;
using Nullean.Plumb.Proxy;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddOpenApi();
// the store holds its notes in memory, so there is one of it; everything else AddModules() registers
// the store takes an id source, and what a singleton takes has to be a singleton too
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>();
// what the view and layout composers take; the composers themselves are found and registered by AddHtml()
builder.Services.AddScoped<Chrome>();
// every page's head loads what Vite built from frontend/src/main.ts
var modules = builder.Services.AddModules().AddJson().AddHtml().EnhanceWithHtmx().AddAssets(a => a.Entry("src/main.ts"));
// who may change a note: its owner, and only a signed-in user's note has one
builder.Services.AddAuthorization(NoteOwner.Add);
// signing in with GitHub, when an OAuth app is configured (GitHub:ClientId and GitHub:ClientSecret)
var github = builder.Configuration["GitHub:ClientId"];
if (github is not null)
{
	_ = modules.AddAuth(auth => auth.GitHub(o =>
	{
		o.ClientId = github;
		o.ClientSecret = builder.Configuration["GitHub:ClientSecret"]!;
	}));
}
builder.Services.AddForwarding();

var app = builder.Build();

app.UseAssets();
app.MapModules();
if (github is not null)
	app.MapSignIn();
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
