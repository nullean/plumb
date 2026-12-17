# Nullean.Plumb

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
		f.Patch.Use((notes, id, patch) => notes.Replace(id, patch.Value));  // PATCH  /notes/{id}   JSON Merge Patch
		f.Delete.Use((notes, id) => notes.Remove(id));               // DELETE /notes/{id}   false is a 404
	}
}
```

```csharp
builder.Services.AddModules().AddJson(AppJson.Default);   // AddModules() and MapModules() are generated
app.MapModules();
```

Nothing is matched by name: an operation that is not declared is not mapped. The entity is a `record` with an `Id`.
[Nullean.Plumb.Html](https://www.nuget.org/packages/Nullean.Plumb.Html) serves the same modules as HTML.

## Jobs

A module with no record, `Module<TService>`, declares work no request starts: on a schedule (`f.Schedule("purge", CronExpression.Daily(hour: 3))`), or that code
starts (`f.FireAndForget(...)`, `f.Background<TIn, TOut>(...)`) and follows through its status to its result. `AddModules().AddJobs()` runs them one run at a
time across instances over an `IJobStore`, with retries, timeouts and telemetry. See [Jobs](https://plumb.nullean.net/jobs).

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

## Sorting and paging a list

A list that returns `Paged<T>` pages by cursor, and a query record can add `Sort<TField>` (`?sort=title,-created`, the
enum's members are the whitelist and an unknown name is a 400), an `int? Limit` that `.Limit(100)` on the operation caps,
and a `Total` flag. `Paged<T>` carries `Total` and `Previous`, and the answer has an RFC 8288 `Link` header with
`next` and `prev`. A service whose cursor is a position can set `Paged<T>.Jump` so the HTML list has numbered pages. The service applies them. See `docs/modules.md`.

## Records under records, and keys of several values

A key can be a record of parsable values. Parts that `Pattern` names come from the parent's path; the rest are the
item's own segments.

```csharp
public readonly record struct LineKey(int Order, int Number);

public sealed class LinesModule : Module<OrderLine, LineKey, LineStore>
{
	protected override string Pattern => "/orders/{order}/lines";

	protected override void Configure(ModuleBuilder<OrderLine, LineKey, LineStore> f)
	{
		f.List.Use((lines, request) => lines.Of(request.Parent<int>("order"))); // GET  /orders/{order}/lines
		f.Create.Use((lines, line) => lines.Add(line));                        // POST /orders/{order}/lines
		f.Show.Use((lines, key) => lines.Find(key));                           // GET  /orders/{order}/lines/{number}
	}
}
```

A new record gets `Id.Order` from the path, whatever the body says. A path that does not parse is a 404. Without
parameters in `Pattern`, `record LockerKey(string Region, int Number)` is `/lockers/{region}/{number}`. The typed routes
take what the path needs: `OrderLineRoutes.List(7)`, `OrderLineRoutes.Show(new LineKey(7, 2))`.

A parent does not have to be in the key: a module with an `int` id under `/threads/{thread:int}/replies` reads it with
`request.Parent<int>("thread")`. Plumb then does not check that an item belongs to that parent, so every call of the
module has to, or one thread's path reads another's reply. A key that includes the parent has no such gap.

Keep `Pattern` a constant, so the typed routes can be written from it. Plumb does not check that a parent exists: refuse
in the service.

A key that routes cannot carry is the error `PLMB010`: it has to be `IParsable`, or a record whose constructor takes
only `IParsable` values it has properties for.

## Caching

```csharp
f.Version(note => note.Version);                  // Show answers an ETag, and honours If-None-Match with a 304
f.Show.CacheControl("private, max-age=60");       // Cache-Control on the success of Show, List or a Download
```

A 304 keeps the `ETag` and the `Cache-Control` and has no body. Errors answer no `Cache-Control`. Plumb sets none by itself:
for an answer that depends on the user, say `private` and add `Vary: Cookie` or `Vary: Authorization` yourself.

## Retries

```csharp
f.Create.Use((payments, payment) => payments.Add(payment)).Idempotent();
f.Action("refund").Use((payments, id) => payments.Refund(id)).Idempotent();
f.Idempotent();                                             // or create and every action of the module
```

```csharp
builder.Services.AddSingleton<IIdempotencyStore, MyStore>(); // yours: Plumb ships none
```

A `POST` with an `Idempotency-Key` header then runs once. The same key again gets the stored status, headers and body,
with `Idempotency-Replayed: true`. A request without the header runs as usual.

| The key | Answer |
|---|---|
| again, while the first request still runs | 409 |
| again, with another path, body, `If-Match` or representation | 422 |
| longer than 255 characters | 400 |

Keys are scoped to the user; anonymous callers share one scope, so their keys should be random. Only a success is kept:
a 4xx, a 5xx or an exception releases the key and the retry runs. A keyed request is not cancelled when its client goes
away, so that the retry finds the answer. Uploads and replaced operations do not honour keys.

Cookies are not stored, so a replay sets none.

`IIdempotencyStore` has three methods:

| Method | Does |
|---|---|
| `ClaimAsync(key, fingerprint)` | takes the key and returns null, or returns the entry that already holds it |
| `CompleteAsync(key, entry)` | keeps the answer |
| `ReleaseAsync(key)` | gives the key up, so the next request with it runs |

`ClaimAsync` must be one atomic step, or two requests that arrive together both run. Expiry is the store's, claims
included: a process that dies mid-request leaves its key claimed. The OpenAPI document does not describe the header or
these answers.

## A client for another app

```csharp
[GenerateClient]
public sealed class NotesModule : Module<Note, Guid, NoteService> { ... }
```

```csharp
var http = new HttpClient { BaseAddress = new Uri("https://notes.example/api/") }; // where the modules are mapped
var notes = new NoteClient(http, AppJson.Default.Options);

var note = await notes.CreateAsync(new Note { Title = "Hello" });
await notes.RenameAsync(note.Id, new Rename { Title = "Hi" });
```

`NoteClient` has a method for each operation the module declares, and is trim and NativeAOT safe.

| Declared | Method |
|---|---|
| `List` | `ListAsync`: a list, a `Paged<T>` or an `IAsyncEnumerable<T>`, taking the query record if there is one |
| `Show`, `Update`, `Patch`, `Delete` | null or false when there is no such item |
| `Version(...)` | `Show`, `Create`, `Update` and `Patch` answer `Versioned<T>`; `Update`, `Patch` and `Delete` take its version |
| actions | what the call returns, when it returns a value |
| `Upload`, `Download`, `Events` | take an `HttpContent`, give a `ClientFile`, give an `IAsyncEnumerable<T>` |
| `.Idempotent()` | an `idempotencyKey` argument |

A refusal throws `ModuleClientException` with the status, the problem and the errors per field. Warnings go to
`OnNotices`. Credentials, retries and timeouts are the `HttpClient`'s.

The client is written into the module's own assembly, from its `Configure`, so the other app references that assembly
(and with it the ASP.NET Core shared framework). Keep modules that have a client in a project of their own, as
`examples/Split` does. Replaced operations, custom routes and `Events.Fragment` are not in the client. A host that also
serves HTML refuses a `multipart/form-data` or `text/plain` upload without its antiforgery token: send another content
type.

## State machines

A `StateMachine<TState, TTrigger>` from Nullean.Entities already says which moves are possible. Map its triggers, and do
not repeat that in `When`:

```csharp
var lifecycle = f.Machine(Post.Lifecycle, post => post.Status);
lifecycle.Action(PostTrigger.Submit).Use((posts, id) => posts.Submit(id));               // POST /posts/{id}/submit
lifecycle.Action<Reason>(PostTrigger.SendBack).Use((posts, id, why) => posts.SendBack(id, why.Text)); // POST /posts/{id}/send-back
```

Each is an ordinary action, possible only where the machine permits its trigger: otherwise a 409, and the default pages
do not offer it. A `When` on it adds to what the machine says. Your call still makes the move. A trigger is an enum
member or a literal, and a trigger the machine never permits fails at start-up. It needs `Show`, which loads the item.

## Services

`AddModules()` registers each module's service and, where there is exactly one implementation, what it takes, as scoped.
Anything you register first wins. A singleton of yours can only take singletons, so register those too:

```csharp
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>(); // takes an IIdSource
```

A singleton of yours that takes a scoped service would keep the first request's instance for good. In `Development` the
host stops at start for that. Elsewhere Plumb checks when the host starts, and stops the app with the types named:

```text
A singleton takes a scoped service, which it would keep from the first request on:
  - ... Cannot consume scoped service 'Notes.IIdSource' from singleton 'Notes.InMemoryNoteStore'.
```

The check builds the container once more, with the framework's own validation, and creates nothing. It sees what
`ServiceDescriptor`s say. A singleton registered with a factory (`AddSingleton(sp => ...)`) is not looked into, and fails
only in `Development`, when the factory asks for the scoped service.

## Partial updates

```csharp
f.Patch.Use((notes, id, patch) => notes.Replace(id, patch.Value));   // PATCH /notes/{id}   null is a 404
```

`PATCH` takes a JSON Merge Patch ([RFC 7396](https://www.rfc-editor.org/rfc/rfc7396)): the members to change, and `null`
for one to clear. A member that is left out keeps its value, an object is merged, and a list is replaced as a whole.
Plumb loads the stored item (`Show` is needed), merges the patch into it, checks the result as `Update` does, and gives
the service a `Patch<T>`: `Value` is the merged record, `Fields` names what the client sent, and `IsSet(nameof(Note.Text))`
asks about one member. It uses the generated JSON metadata of the record and no reflection, so it is trim and NativeAOT safe.

- **Media type.** `application/merge-patch+json` or `application/json`: anything else is a 415. `OpenAPI` lists both.
- **Null** clears a member the record can hold null in. Null for one it cannot (`string`, `int`, an object that is not
  nullable) is a 400 keyed by the member. Inside a dictionary a null is kept as a null, not a removed key.
- **Rules, versions and guards** are `Update`'s: `Check` runs on the merged record, `Version(...)` needs `If-Match` (412, 428),
  and a `When` or an `Authorize` on `Update` applies to a patch too, so a patch cannot do what an update may not. Give
  `Patch` its own `When` and `Authorize` to narrow it further. Authorization added to the endpoint
  (`.Endpoint(e => e.RequireAuthorization(...))`) is per operation: add it to `Patch` as well.
- **JSON only.** Forms have no `PATCH`, and there is no validate route.
- **The typed client** gets `PatchAsync(id, JsonObject changes)` (and a `version` when there is one).

## Validate routes

`AddModules().AddJson().AddValidateRoutes()` maps `POST /notes/_validate`, `/notes/{id}/_validate` and
`/notes/{id}/{action}/_validate`: the write's checks and permissions, without the write.

## OpenAPI

Plumb describes each JSON route to ASP.NET. Add `Microsoft.AspNetCore.OpenApi` and `MapOpenApi()` for the document,
and `MapApiReference()` for a [Scalar](https://scalar.com) page over it.

- **Operation ids** are the module and what it does: `Notes.List`, `Notes.Get`, `Notes.Create`, `Notes.Update`,
  `Notes.Patch`, `Notes.Delete`, `Notes.Archive`, `Notes.RemoveArchived`. `Module` is dropped from the class name. They are also the
  routes' endpoint names, so a second one of a kind (a module mapped twice) is numbered: `Notes.Get2`. Set your own with
  `.Endpoint(e => e.WithName("..."))`.
- **Errors** are problem details, per route. 401, 403 and 406 are not listed.
- **Actions** are described by what the call returns: nothing or `bool` is a 204, a value or a `Result<T>` is a 200.
- **Lists** have the fields of their query record and, when paged, the `items` and `next` shape.
- **Warnings** wrap the value as `{ "value": ..., "notices": [...] }`. On net11.0 a status that can do that is
  described as either shape. net10.0 allows one shape per status, so it describes the value alone.

Posting an action without a body needs no `Content-Type` and no token, also in a host with HTML, from a client or from
the app's own page.

### API reference page

```csharp
app.MapOpenApi();
app.MapApiReference(); // GET /scalar, in Development only
```

The page is a few lines of HTML that load Scalar's standalone script from a CDN (`ApiReference.DefaultScript`, pinned to
one version). The alternative, a package that embeds Scalar's 5 MB bundle, would ship it in every app, whether the page
is on or not. The page is off outside Development: pass `always: true` to map it everywhere, and
`pattern:`, `document:` and `script:` to move it. Nothing is fetched at build time.

The page has no inline script, so a strict `Content-Security-Policy` needs `script-src` to allow the script's origin
(and `style-src` to allow inline styles, which Scalar sets). An app that is offline, or allows no other origin, serves
a copy of the script and passes its path as `script:`.

### Deprecating an operation

```csharp
f.Delete.Use((s, id) => s.Remove(id)).Deprecated(sunset: new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero));
```

Every response of that operation carries `Deprecation: @1781000000` ([RFC 9745](https://www.rfc-editor.org/rfc/rfc9745):
a structured-field date, the day it was deprecated, which is `since:` or the moment `Deprecated` is called) and
`Sunset: Wed, 30 Jun 2027 00:00:00 GMT` ([RFC 8594](https://www.rfc-editor.org/rfc/rfc8594): an HTTP-date). The
OpenAPI document marks the operation `deprecated: true` on net11.0; net10.0's generator ignores it. A `documentation:` link is sent as
`Link: <...>; rel="deprecation"`. The operation keeps answering after the date: removing it is yours to do. An
operation given to `Replace` is not changed, and the generated typed client does not mark its method `[Obsolete]`.

Plumb has no API versions: use `Asp.Versioning` for those.

## Telemetry

Every operation of a module is a span, a count and a duration, and a few refusals are log lines. Nothing is on until you
listen: with no listener and the log level above `Information`, an operation costs a few checks. The span and meter are
both named `Nullean.Plumb`. The code is AOT-safe (a static `ActivitySource` and `Meter`, `[LoggerMessage]` logs).

```csharp
builder.Services.AddOpenTelemetry()
	.WithTracing(t => t.AddSource("Nullean.Plumb"))
	.WithMetrics(m => m.AddMeter("Nullean.Plumb"));
```

| What | Name | Notes |
|---|---|---|
| Span | `plumb.<module>.<operation>` | A child of the request's span. `Error` status for a 5xx or an exception, with `error.type` and no message. |
| Counter | `plumb.operations` | Unit `{operation}`: one per finished operation. |
| Histogram | `plumb.operation.duration` | Unit `s`. |

The span and both metrics carry these tags. The span also has `http.response.status_code`.

| Tag | Value |
|---|---|
| `plumb.module` | the module's class name without `Module`, in lower case: `payments` |
| `plumb.entity` | the record's type name: `Payment` |
| `plumb.operation` | `list`, `show`, `create`, `update`, `delete`, `events`, an action's or a download's name, `create.form` (the page a browser asks for) or `update.validate` (a [validate route](#validate-routes)) |
| `plumb.outcome` | `ok`, `not_found`, `denied`, `conflict` (409, 412, 428), `invalid` (any other 4xx) or `error` |

Names come from your code. An id, a path, a query, a header or a body is never a tag or part of a log line.

| Log | Level | When |
|---|---|---|
| a conflict | `Information` | an operation answered 409 |
| a refused key | `Information` | an `Idempotency-Key` was used for another request (422) |
| a replay | `Information` | an `Idempotency-Key` was answered from the store |
| a stale version | `Information` | `If-Match` was missing (428) or out of date (412) |
| a refused validate | `Debug` | a validate route answered 4xx |

They go to the category `Nullean.Plumb`. A request the framework refuses before the operation runs (authentication,
authorization, routing, rate limits) is not seen: it never reaches Plumb.

## What a request gets

| Problem | Answer (`application/problem+json`) |
|---|---|
| Nothing in `Accept` can be written | 406, before anything runs |
| `Content-Type` cannot be read | 415 |
| Malformed or empty body | 400, with line and position |
| Wrong type or missing `required` member | 400, `errors` keyed by the JSON path |
| A broken rule | 400, every one at once, keyed by the JSON name or the rule's id |
| The service throws `ConstraintViolationException` | 400 |

`Create` runs `Validate`, `Update` runs `Check` against the stored value, so rules about a change apply, and `Patch` runs it on the merged record. Warnings never
reject: they come back as `notices`.
