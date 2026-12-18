---
navigation_title: Getting started
---

# Getting started

{{product}} has three ways in: a template that makes the whole app, one file you can run with `dotnet run`, and a
package added to an app you already have. The template and a file-based app need the .NET 11 SDK; the packages
themselves target `net10.0` and `net11.0`.

## From the template

```sh
dotnet new install Nullean.Plumb.Templates
dotnet new plumb -n Acme.Notes
dotnet run --project Acme.Notes/Acme.Notes.Web
```

The template makes the three projects a slice is read in: a `.Domain` of records and their
[Nullean.Entities](https://entities.nullean.net) rules, a `.Services` of plain services, and the web host, which holds the
modules that say which method does what. The web host answers JSON and HTML on the same routes.

It also makes a `.Tests` project that starts the app in memory with [Testing](testing.md), a GitHub Actions workflow
that builds, tests and publishes the app NativeAOT, and a `Dockerfile` that runs the native binary on a `runtime-deps`
image as a non-root user:

```sh
dotnet test --solution Acme.Notes/Acme.Notes.slnx
docker build -t acme-notes Acme.Notes && docker run --rm -p 8080:8080 acme-notes
```

## In one file

[A whole app in one file](single-file.md) is a notes app you run with `dotnet run notes.cs`. It takes {{product}} from
nuget.org, so that file and its stylesheet are all you need.

## In an app you have

```sh
dotnet add package Nullean.Plumb
```

Then register the modules and map them. `AddModules()` and `MapModules()` are generated:

```csharp
builder.Services.AddModules().AddJson(AppJson.Default);
app.MapModules();
```

`AppJson` is your own source-generated context, which NativeAOT needs. Plumb cannot write it for you: the System.Text.Json
generator does not see another generator's output. It does the next best thing. A type of a module that no
`[JsonSerializable]` lists (the entity, and `IReadOnlyList` of it) is the build error `PLMB005`, with a quick fix in the IDE
that adds every missing one at once, and an app that still starts without one stops at start naming the type.

```csharp
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(IReadOnlyList<Note>))]
internal sealed partial class AppJson : JsonSerializerContext;
```

[Modules](modules.md) covers what a module declares. For HTML pages as well, add `Nullean.Plumb.Html` and `.AddHtml()`: see
[HTML](html.md).

## Which package do I need?

| Package | Add it when | Docs |
|---|---|---|
| `Nullean.Plumb` | you want routes, JSON, problem details and OpenAPI from a module | [Modules](modules.md) |
| `Nullean.Plumb.Html` | the same modules should answer HTML: RazorSlices pages, forms, htmx and antiforgery | [HTML](html.md) |
| `Nullean.Plumb.Proxy` | a route should forward to another HTTP service | [Proxy](proxy.md) |
| `Nullean.Plumb.Assets` | a Vite or other frontend build should be embedded and served | [Frontend assets](assets.md) |
| `Nullean.Plumb.Auth` | users sign in with OpenID Connect or GitHub | [Signing in](auth.md) |
| `Nullean.Plumb.Sqlite` | the data should survive a restart and the module is plain CRUD: entities as JSON documents in a SQLite file | [Data access](data.md) |
| `Nullean.Plumb.Content` | some pages are only content: a folder of Markdown files with front matter | [Content](content.md) |
| `Nullean.Plumb.Testing` | a test project should start the app or a module in memory | [Testing](testing.md) |
| `Nullean.Plumb.Templates` | you want `dotnet new plumb` | this page |
