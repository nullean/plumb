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
| `Acme.Notes.Tests` | [TUnit](https://tunit.dev) tests that start the whole app in memory with [Nullean.Plumb.Testing](../Nullean.Plumb.Testing/README.md) |

Next to the projects:

| File | What it does |
|---|---|
| `.github/workflows/ci.yml` | on a pull request and on `main`: builds and tests, publishes the web project NativeAOT and starts the binary, and builds the image. Actions are pinned to commits |
| `Dockerfile` | publishes the NativeAOT binary and runs it on a `runtime-deps` image as the image's non-root user, on port 8080 |
| `global.json` | makes `dotnet test` run on Microsoft.Testing.Platform, which TUnit uses |

```sh
dotnet test --solution Acme.Notes.slnx
docker build -t acme-notes . && docker run --rm -p 8080:8080 acme-notes
```


Before it runs in a container or on several instances, say where the Data Protection keys go, or each restart signs everyone out and refuses open forms: see [Data Protection keys](https://github.com/nullean/plumb/blob/main/docs/security.md#data-protection-keys).

## A module for the next record

```sh
dotnet new plumb-module --entity Invoice --id Guid --namespace Acme.Notes.Web.Modules   # run in the web project's folder
```

It writes `Invoices/` with the record and its rules, a service and an in-memory store, the module (its route written out, `/invoices`) and a test. `--id` is `Guid`, `int` or `string`, and the service makes the id;
`--plural Categories` names the folder and the module when an `s` is not it. Then register the store, `builder.Services.AddSingleton<InvoiceStore>();`, because a service is made for each request and what it keeps must not be.
Move the record to the domain project and the store behind an interface when you want the same layers as the app's `Notes`. The test uses `PlumbHost.ForApp<Program>()` like `Notes`' and has not been run against a generated app.

`/notes` answers a browser with pages and anything that asks for JSON with JSON. The document is at `/openapi/v1.json`.
The web project publishes NativeAOT, so a JSON type you add goes on the `AppJson` context in `Program.cs`.
