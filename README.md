<p align="center">
  <img src="nuget-icon.png" width="96" height="96" alt="Nullean.Plumb">
</p>

<p align="center">Vertical slices for ASP.NET Core without the plumbing.</p>

A `.Domain` project holds records and their [Nullean.Entities](https://entities.nullean.net) rules, a `.Services` project
holds plain services, and the web project says which method does what. Plumb supplies routes, content negotiation,
validation, problem details, forms and pages. It is trim and NativeAOT safe.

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
		f.Action("archive").Use((notes, id) => notes.Archive(id));
	}
}
```

```csharp
builder.Services.AddModules().AddJson().AddHtml();
app.MapModules();
```

```sh
dotnet new install Nullean.Plumb.Templates
dotnet new plumb -n Acme.Notes    # domain, services and a web host; needs the .NET 11 SDK
dotnet run --project Acme.Notes/Acme.Notes.Web
```

| Package | |
|---|---|
| [Nullean.Plumb](src/Nullean.Plumb/README.md) | modules, routes, JSON, ProblemDetails, OpenAPI |
| [Nullean.Plumb.Html](src/Nullean.Plumb.Html/README.md) | RazorSlices pages, forms, htmx, antiforgery |
| [Nullean.Plumb.Proxy](src/Nullean.Plumb.Proxy/README.md) | forwarding to another HTTP service |
| [Nullean.Plumb.Assets](src/Nullean.Plumb.Assets/README.md) | a Vite or other frontend build, embedded and served |
| [Nullean.Plumb.Auth](src/Nullean.Plumb.Auth/README.md) | sign-in with OpenID Connect and GitHub, the login and logout routes |
| [Nullean.Plumb.Sqlite](src/Nullean.Plumb.Sqlite/README.md) | a SQLite store for modules with plain CRUD |
| [Nullean.Plumb.Content](src/Nullean.Plumb.Content/README.md) | a folder of Markdown files as pages, in the app's layout |
| [Nullean.Plumb.Testing](src/Nullean.Plumb.Testing/README.md) | starting the app or a module in memory, and assertions on problem details and `422` forms |
| [Nullean.Plumb.Templates](src/Nullean.Plumb.Templates/README.md) | the `dotnet new plumb` template |

[`examples/`](examples) has one app that answers HTML and JSON, the same domain split into an API host and an HTML
host, and [`Club`](examples/Club/Club.Web/README.md), a members' directory that shows what the pages do in the browser:
validation, htmx, search and infinite scroll. See [AGENTS.md](AGENTS.md) to build them.

For a whole app in one file, run [`examples/SingleFile/notes.cs`](examples/SingleFile/notes.cs) with the .NET 11 SDK. It
uses the packages from nuget.org, so that file and the `notes.css` next to it are all you need:

```sh
dotnet run examples/SingleFile/notes.cs -- --urls http://localhost:5080   # then open http://localhost:5080
```
