---
navigation_title: One file
---

# A whole app in one file

[`examples/SingleFile/notes.cs`](https://github.com/nullean/plumb/blob/main/examples/SingleFile/notes.cs) is a notes app
in one .NET [file-based app](https://learn.microsoft.com/dotnet/core/sdk/file-based-apps). It answers HTML and JSON on
the same routes, with the default pages and no `.cshtml`. It takes {{product}} from nuget.org, so that file and its
stylesheet, [`notes.css`](https://github.com/nullean/plumb/blob/main/examples/SingleFile/notes.css), are all you need.
With the .NET 11 SDK:

```sh
dotnet run notes.cs -- --urls http://localhost:5080
```

Then open `http://localhost:5080`, which redirects to `/notes`.

## The packages

```csharp
#:sdk Microsoft.NET.Sdk.Web
#:package Nullean.Plumb.Html@0.2.0
#:package Nullean.Entities@0.6.1
```

`Nullean.Plumb.Html` brings `Nullean.Plumb` with it. Name `Nullean.Entities` too: the source generator behind
`[Constraints]` does not come with {{product}}.

## The app

A [module](modules.md) says which method of the service answers each operation:

```csharp
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Use(notes => notes.All());
		f.Show.Use((notes, id) => notes.Find(id));
		f.Create.Use((notes, note) => notes.Add(note));
		f.Update.Use((notes, id, note) => notes.Replace(id, note));
		f.Delete.Use((notes, id) => notes.Remove(id));
	}
}
```

The rest of the file is the `Note` record, the `NoteService` that holds notes in memory, and the host:

```csharp
var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddSingleton<NoteService>();
builder.Services.AddModules().AddJson().AddHtml();
builder.Services.AddSingleton<IHeadContent, Styles>();

var app = builder.Build();
app.MapModules();
app.MapGet("/", () => Results.Redirect("/notes"));
app.Run();
```

A file-based app publishes NativeAOT, so JSON needs a source-generated `JsonSerializerContext`, `AppJson` here.

## Style the pages

The default pages come unstyled. `notes.css` sits next to `notes.cs` and is built into the app:

```csharp
#:property FileBasedProgramsItemMapping=.css=EmbeddedResource
#:include notes.css
```

`#:include` does not know `.css` on its own, so the property says what kind of item it is. The mapping replaces the
built-in one: to `#:include` other files too, list their extensions in it, separated by `;`.

An `IHeadContent` adds to the `<head>` of every page, so `Styles` reads the resource and returns it as a `<style>`
element: no `.cshtml` and no static files. The published binary carries the stylesheet inside it.

## Ask for JSON

A request that names no `Accept` header, or `*/*`, gets HTML. `curl` sends `*/*`, so ask for JSON:

```sh
curl http://localhost:5080/notes -H 'Accept: application/json'
curl http://localhost:5080/notes -H 'Accept: application/json' -H 'Content-Type: application/json' -d '{"title":"Sketch the routes"}'
```

Without the `Accept` header, the second call still creates the note, but answers with the 303 redirect a form gets.

## Publish it

```sh
dotnet publish notes.cs -o out
./out/notes
```
