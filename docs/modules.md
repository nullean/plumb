---
navigation_title: Modules
---

# Modules

Vertical slices for ASP.NET Core without the plumbing: a module says which method of your service does what, and gets
routes, validation from the record's [Nullean.Entities](https://entities.nullean.net) rules, problem details and OpenAPI.
Trim and NativeAOT safe.

```csharp
public sealed class NotesModule : Module<Note, Guid, NoteService>
{
	protected override void Configure(ModuleBuilder<Note, Guid, NoteService> f)
	{
		f.List.Use(notes => notes.All());                            // GET    /notes
		f.Show.Use((notes, id) => notes.Find(id));                   // GET    /notes/{id}   null is a 404
		f.Create.Use((notes, note) => notes.Add(note));              // POST   /notes
		f.Update.Use((notes, id, note) => notes.Replace(id, note));  // PUT    /notes/{id}   null is a 404
		f.Delete.Use((notes, id) => notes.Remove(id));               // DELETE /notes/{id}   false is a 404
	}
}
```

```csharp
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddModules().AddJson();   // AddModules() and MapModules() are generated
app.MapModules();
```

Nothing is matched by name: an operation that is not declared is not mapped. The entity is a `record` with an `Id`.
[Nullean.Plumb.Html](html.md) serves the same modules as HTML.

## Overriding

Each level owns more of the request.

```csharp
f.Create.Use((notes, note) => notes.AddDraft(note));                       // your service call
f.Update.Use(...).Endpoint(e => e.RequireAuthorization("editors"));        // add to the endpoint
f.Delete.Replace(routes => routes.MapDelete("/{id:guid}", Archive.Handle)); // your own minimal API handler
```

`UseAsync` takes the `ValueTask` form with a `CancellationToken`. A replaced handler answers with `Respond.*` to keep
negotiating, and does its own validation.

## Beyond CRUD

```csharp
f.Action("archive").Use((notes, id) => notes.Archive(id));                     // POST /notes/{id}/archive
f.Action<Rename>("rename").Use((notes, id, input) => notes.Rename(id, input.Title)); // the input is validated
f.CollectionAction("remove-archived").Use(notes => notes.RemoveArchived());    // POST /notes/remove-archived
f.Routes(routes => routes.MapGet("/export", Export.Handle));                   // any minimal API
f.Group(g => g.RequireAuthorization("editors"));                               // every route of this module
```

`app.MapModules().RequireRateLimiting("api")` applies to every module, `AddModules().Group<NotesModule>(...)` adds to one
from the host, and a slice with no entity implements `IModule.AddRoutes`. Typed URLs are generated: `NoteRoutes.Archive(id)`.

## What a call can see

Any lambda can take a `RequestContext` after its own arguments: the user, the clock and the cancellation token.
Services stay free of HTTP types.

```csharp
f.Show.Use((notes, id, request) => notes.FindFor(request.User, id));
```

## Lists

`Query<T>()` reads the query string into a record, by property name and whatever the casing. It fills strings, numbers,
booleans, enums, anything `IParsable`, and a repeated key into a list of strings. The record's `[Constraints]` are
checked before the call. It needs a parameterless constructor (`PLMB008`), and a property a query cannot fill is
`PLMB009`.

```csharp
f.List.Query<NoteSearch>().UsePaged((notes, search) => notes.Page(search.Q, search.Cursor));
```

| Call | JSON | HTML |
| --- | --- | --- |
| `Use` | an array | a table |
| `UsePaged`, returning `Paged<T>(Items, Next)` | `{"items": [...], "next": "..."}` | a table with a Next link (`?cursor=`) |
| `UseStream`, returning `IAsyncEnumerable<T>` | an array, sent item by item | a table, once all have arrived |

A query record is not yet described in OpenAPI, nor is the shape of a paged answer.

## Services

`AddModules()` registers each module's service and, where there is exactly one implementation, what it takes, as scoped.
Anything you register first wins. A singleton of yours can only take singletons, so register those too:

```csharp
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>(); // takes an IIdSource
```

## What a request gets

| Problem | Answer (`application/problem+json`) |
|---|---|
| Nothing in `Accept` can be written | 406, before anything runs |
| `Content-Type` cannot be read | 415 |
| Malformed or empty body | 400, with line and position |
| Wrong type or missing `required` member | 400, `errors` keyed by the JSON path |
| A broken rule | 400, every one at once, keyed by the JSON name or the rule's id |
| The service throws `ConstraintViolationException` | 400 |

`Create` runs `Validate`, `Update` runs `Check` against the stored value, so rules about a change apply. Warnings never
reject: they come back as `notices`.
