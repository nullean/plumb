# Nullean.Plumb.Templates

A `dotnet new` template for a [Nullean.Plumb](https://github.com/nullean/plumb) app: a domain, its services and one web
host that answers HTML and JSON on the same routes. Trim and NativeAOT safe. Needs the .NET 11 SDK.

```sh
dotnet new install Nullean.Plumb.Templates
dotnet new plumb -n Acme.Notes
cd Acme.Notes
dotnet run --project Acme.Notes.Web     # http://localhost:5080
```

| Project | What is in it |
|---|---|
| `Acme.Notes.Domain` | the `Note` record and its rules, with no web reference |
| `Acme.Notes.Services` | `NoteService` and an in-memory `INoteStore` to replace with your database |
| `Acme.Notes.Web` | `NotesModule`, one page of its own (`ShowPage.cshtml`), a layout and the OpenAPI document |

`/notes` answers a browser with pages and anything that asks for JSON with JSON. The document is at `/openapi/v1.json`.
The web project publishes NativeAOT, so a JSON type you add goes on the `AppJson` context in `Program.cs`.
