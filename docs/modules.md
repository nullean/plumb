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
builder.Services.AddModules().AddJson(AppJson.Default);   // AddModules() and MapModules() are generated
app.MapModules();
```

Nothing is matched by name: an operation that is not declared is not mapped. The entity is a `record` with an `Id`.
[Nullean.Plumb.Html](html.md) serves the same modules as HTML. A module with no record, `Module<TService>`, declares [jobs](jobs.md): work on a schedule, or that code starts; an action can [start one and answer `202 Accepted`](jobs.md#answering-202-accepted-actions-that-start-jobs).

## What was mapped

In Development the app logs a table of the routes its modules mapped once it has started: the method, the pattern, the module
and who may call it (`open`, `anonymous`, `signed in`, `policy admin`, `roles staff`). It is how to see that a policy landed
on the route you meant, and nothing is logged in any other environment.

```
The routes of the modules (Development only):
  GET   /notes/            NotesModule  open
  POST  /notes/            NotesModule  signed in
  PUT   /notes/{id}        NotesModule  policy owner
```

## Overriding

Each level owns more of the request.

```csharp
f.Create.Use((notes, note) => notes.AddDraft(note));                       // your service call
f.Update.Use(...).Endpoint(e => e.RequireAuthorization("editors"));        // add to the endpoint
f.Delete.Replace(routes => routes.MapDelete("/{id:guid}", Archive.Handle)); // your own minimal API handler
```

`UseAsync` takes the `ValueTask` form with a `CancellationToken`. Handing `Use` an async lambda is a build error that says
so, rather than a call nobody awaits. An action declared twice in one module is `PLMB015`, and an operation given a body
twice (`f.List.Use(...)` and again) is `PLMB016`: the build fails instead of the second one quietly winning. A replaced handler answers with `Respond.*` to keep
negotiating, and does its own validation.

## The route

A module lives under the plural of its entity's name: `Note` is `/notes`, `OrderLine` is `/order-lines`, and the usual
irregular nouns are known (`Person` is `/people`, `Child` is `/children`). Anything else is said on the class:

```csharp
[Module("/crew")]                         // a literal, so the typed routes are written at build time
public sealed class PeopleModule : Module<Person, int, PersonStore> { ... }
```

`protected override string Pattern => "/crew";` does the same, and a pattern may carry a parent's parameter
(`[Module("/teams/{teamId}/members")]`). The default needs no attribute; the attribute is for when it is not what you want.

A list, an item and a download answer `HEAD` as well as `GET`: the same status and headers (an item's `ETag` and its `304`, a
download's length and ranges), no body. `HEAD` is not in the OpenAPI document. `OPTIONS` is left to the CORS middleware.

## Beyond CRUD

```csharp
f.Action("archive").Use((notes, id) => notes.Archive(id));                     // POST /notes/{id}/archive
f.Action<Rename>("rename").Use((notes, id, input) => notes.Rename(id, input.Title)); // the input is validated
f.CollectionAction("remove-archived").Use(notes => notes.RemoveArchived());    // POST /notes/remove-archived
f.Routes(routes => routes.MapGet("/export", Export.Handle));                   // any minimal API
f.Group(g => g.RequireAuthorization("editors"));                               // every route of this module
```

By default `AddModules()` exposes every module the project can see, in it or in a library it references. A host that wants
some of them says so, and then only those have routes and a place in the navigation:

```csharp
builder.Services.AddModules(m => m.Add<NotesModule>().Add<TagsModule>()).AddJson();
```

A type in the list that is not a module is an `InvalidOperationException` when `MapModules()` runs, and the modules left
out are logged at `Information`. A host that calls `AddModules()` and never `MapModules()` is warned at start.

`app.MapModules().RequireRateLimiting("api")` applies to every module, `AddModules().Group<NotesModule>(...)` adds to one
from the host, and a slice with no entity implements `IModule.AddRoutes`. Typed URLs are generated: `NoteRoutes.Archive(id)`.

## What a call can see

Any lambda can take a `RequestContext` after its own arguments. It is one argument however much it holds, and services
stay free of HTTP types: pass them the values they need.

```csharp
f.Show.Use((notes, id, request) => notes.Find(id, request.Headers["X-Tenant"]));
```

| `RequestContext` | |
| --- | --- |
| `User` | the signed-in user and their claims |
| `Headers`, `Cookies` | what the request sent |
| `ResponseHeaders`, `ResponseCookies` | what to answer with |
| `Time`, `Cancellation` | the clock and the request's cancellation token |
| `ExpectedVersion` | the version a change says it started from |

```csharp
f.Show.Use((notes, id, request) =>
{
	request.ResponseCookies.Append("last-note", $"{id}", new CookieOptions { HttpOnly = true, Secure = true });
	return notes.Find(id);
});
```

A stream (`UseStream`, `Events`, `Download.Write`) sends its headers before its first item, so set them before
returning the stream, not inside it. A call that grows long can be a method: `f.Show.Use(NoteCalls.Find)`.

A service that would rather read the request itself can take `IHttpContextAccessor`, after
`builder.Services.AddHttpContextAccessor()`. It then depends on HTTP: there is no request outside one, and a test has to
make one up.

## Not now, not you

`When` says which items an update, a delete or an action applies to. Anything else is a 409, and the default pages do
not offer it. It needs `Show`, which loads the item.

```csharp
f.Delete.When(note => note.Archived).Use((notes, id) => notes.Remove(id));
f.Action("publish").When((post, request) => post.Author == request.User.Identity?.Name).Use(...);
```

Default pages also leave out what the endpoint's authorization would refuse (policies are evaluated without a
resource). In your own page, ask `Model.Can("delete")` or `Model.Can("publish")`.

## Signing in

Authentication and authorization are ASP.NET's: register a scheme and require it on a module, an operation or the lot.

```csharp
f.Group(g => g.RequireAuthorization());                                              // every route of this module
f.Delete.Use(...).Endpoint(e => e.RequireAuthorization(p => p.RequireClaim("role", "admin")));
```

### Who may, for this item

A rule about the item is an ordinary resource-based policy. `Authorize` names it, and the loaded item is its resource:

```csharp
builder.Services.AddAuthorization(o => o.AddPolicy("author", p => p.AddRequirements(new AuthorOnly())));
builder.Services.AddSingleton<IAuthorizationHandler, AuthorOnlyHandler>(); // AuthorizationHandler<AuthorOnly, Post>
```

```csharp
f.Update.Authorize("author").Use((posts, id, post) => posts.Replace(id, post));
f.Action("publish").Authorize("author").When(post => !post.Published).Use((posts, id) => posts.Publish(id));
```

Anonymous users are challenged and others get a 403, before `When` or the version is looked at, and the default pages
do not offer it. It works on `Show`, `Update`, `Delete`, item actions, downloads and uploads, each on its own:
`Show.Authorize` does not guard the edit page, `Update.Authorize` does. It needs `Show`, which loads the item.

A list is narrowed by the service, from `request.User`. Returning null from `Show` for someone else's item is a 404,
which does not say that it exists.

[Nullean.Plumb.Auth](auth.md) sets up OpenID Connect and GitHub sign-in for you.

A scheme that signs in by redirecting (cookies, OpenID Connect, OAuth) suits a browser only, so on a module's routes:

| Client | Not signed in | Not allowed |
| --- | --- | --- |
| A browser | redirected, as the scheme says | redirected, or a page if the scheme only says 403 |
| htmx | 401 with `HX-Redirect`, so the whole page goes | 403 with `HX-Redirect` |
| JSON, events | 401 problem details | 403 problem details |

`Location` stays on a 401 or 403 for a client that can use it. Routes you map yourself are left alone, and
`.AllowCookieRedirect()` on an endpoint leaves that one alone too.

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

**An app with tenants.** The client has no tenant argument: the tenant is the `HttpClient`'s, whichever way the app takes it. By header, `http.DefaultRequestHeaders.Add("X-Tenant", "acme")`;
by host, a `BaseAddress` of `https://acme.example/api/`; by the first segment of the path, a `BaseAddress` of `https://example/acme/api/` (keep the trailing `/`, the client's routes are relative to it).
A client with no tenant gets the `404` of any request that is nobody's, as a `ModuleClientException`, and an item of another tenant is `null`, as for any item that is not there. One client per tenant, made from
`IHttpClientFactory` with a named client, is the usual shape.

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

## Changes that collide

```csharp
f.Version(note => note.Version);
f.Update.UseResult((notes, id, note, request) => notes.Replace(id, note, request.ExpectedVersion));
```

Show answers the version as an `ETag`. Update, patch and delete have to send it back, as `If-Match` or in the hidden field
the forms carry: 412 when the item has changed since, 428 when nothing was sent. Actions are not checked.

Show also answers a conditional GET. A client that sends the version it holds as `If-None-Match` (a tag, a list of
tags, weak or strong, or `*`) gets a 304 with the `ETag` and no body, for JSON and HTML pages alike. The service is
still called, because the version comes from the item: the saving is the body, not the lookup. A refusal (404, 403) is
answered before the version is compared.

## Cache-Control

```csharp
f.Show.CacheControl("private, max-age=60").Use((notes, id) => notes.Find(id));
f.List.CacheControl("public, max-age=5").UsePaged(...);
```

`CacheControl` on `Show`, `List` or a `Download` sets the header on the success of that operation only. Errors and
all other operations answer none, and a 304 keeps it. Plumb never chooses one for you and does not know whether an
answer depends on who asks. When it does, write `private` and add a `Vary` for what tells users apart, for example
`Vary: Cookie` or `Vary: Authorization`, in your own middleware or a `Group` filter: Plumb adds only `Vary: Accept`.
The value is a string, so any directive works and nothing is checked beyond being a single line.

Plumb's check alone cannot stop two writes that arrive together. Compare and write in one step in the service, and
refuse with a violation whose `ConstraintId` is `"conflict"`, which is answered with a 409. Mark the property
`[Editable(false)]` so no form edits it.

A delete can refuse with reasons too: `f.Delete.UseResult(...)`.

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

A client can ask whether a write would be accepted, without making it:

```csharp
builder.Services.AddModules().AddJson().AddValidateRoutes();
```

| Write | Ask at |
| --- | --- |
| `POST /notes` | `POST /notes/_validate` |
| `PUT /notes/{id}` | `POST /notes/{id}/_validate` |
| `POST /notes/{id}/rename` | `POST /notes/{id}/rename/_validate` |

```bash
curl -i localhost:5000/notes/_validate -H 'Content-Type: application/json' -d '{"title":""}'
```

A value that would be accepted is a 204. A refusal is the answer the write would give, with the same problem details.

The body is read as the write reads it, and the rules of the type are checked, the ones about a change included. The
route takes the same authorization, `When`, antiforgery and route conventions as the write. It takes no `If-Match` and no
`Idempotency-Key`.

The service's write is never called, so **a rule the service checks itself is not asked**: a unique name the store
enforces still shows only on the write.

An operation replaced with `Replace` has no validate route. The routes are not in the OpenAPI document or the generated
client.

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

### Sort, page size, total and links

Cursor paging stays the default. A page can also take an order, a size and a count, each from the query record, and it
sends the pages around it in a `Link` header. Plumb reads and checks the values. The service applies them, so nothing
is an expression tree and nothing reflects over your types.

```csharp
public enum NoteField { Title, Created }

public sealed record NoteSearch
{
	public string? Q { get; init; }
	public Sort<NoteField> Sort { get; init; } = Sort<NoteField>.By(NoteField.Created);
	public int? Limit { get; init; }
	public bool Total { get; init; }
	public string? Cursor { get; init; }
}

f.List.Query<NoteSearch>().UsePaged((notes, search) => notes.Page(search)).Limit(100);
```

```bash
curl -i 'localhost:5000/notes?sort=-created,title&limit=20&total=true'
```

| Control | What Plumb does | What the service does |
| --- | --- | --- |
| `Sort<TField>` | The members of the enum are the whitelist. `?sort=title,-created` is `title` ascending, then `created` descending, with the enum's names in any casing. An unknown or repeated name is a 400 that lists the allowed ones. | Reads `search.Sort.Fields` (a `Field` and `Descending` each) and sorts however its store does. |
| `Limit(max)` on the operation | `?limit=` under 1, over `max` or not a number is a 400 that names the maximum. Plumb does not clamp: it cannot rewrite your record. | Reads an `int? Limit` of the record and falls back to its own default. |
| `Total` | A `Paged<T>` with `Total` set writes `"total"` into the JSON, the typed client reads it, and the description lists it. | Counts only when the record's `Total` flag (`?total=true`) is set, as an exact count can be slow. Without it the body is as before. |
| `Link` header | Sent for a `Paged<T>`: `rel="next"` from `Next` and `rel="prev"` from `Previous`, each this request again with the other parameters kept and `cursor` replaced. An empty `Previous` is the first page. | Sets `Previous` when it can tell, which a forward-only cursor cannot. |

```http
Link: </notes?sort=-created&limit=20&cursor=20>; rel="next", </notes?sort=-created&limit=20>; rel="prev"
```

`Sort<TField>.ToString()` writes the order back as it is in a query string, and `DescendingBy(field)` says which way a
field is sorted (null when it is not), for a page that builds its own column headers. The default list page makes those
headers links and, with a total, shows a numbered pager when the service sets `Paged<T>.Jump` (see
[Sorted columns, the total and numbered pages](html.md#sorted-columns-the-total-and-numbered-pages)). It leaves
`sort`, `limit` and `total` out of the search form and keeps what was asked as hidden fields. The `Link` header is not in the
OpenAPI document.

Plumb does not know what a cursor looks like: the service made it. A cursor that the service cannot read should be a `400`
and not page one, so give the record's `Cursor` the shape the service writes, as a constraint:

```csharp
[Constraints]
public sealed partial record NoteSearch
{
	[RegularExpression("^[0-9]{0,9}$", ErrorMessage = "A cursor is what a page sent as next.")]
	public string? Cursor { get; init; }
}
```

`?cursor=garbage` is then a `400` that names `cursor`, and a cursor past the end is still an empty page.

### Keeping answers on the server

`CacheControl` saves a client's bandwidth. `Cache` saves the service call and the rendering, with ASP.NET Core's output cache:

```csharp
f.List.Cache(TimeSpan.FromMinutes(5));
f.Show.Cache(TimeSpan.FromMinutes(5));
```

```csharp
app.UseAuthorization();
app.UseOutputCache();   // after authorization; Plumb says once in the log if it is missing
```

A create, update, patch, delete or action of the module evicts what it made stale before it answers: the list, and the item it
names (or every item, for an action on the collection). The lifetime is only a limit for what changes outside Plumb. An answer is
kept for each `Accept`, `HX-Request` and query it was asked with. Only a `200` JSON answer to a request with no identity (no
`Authorization` header, no cookie, no signed-in user) is kept, so a page, which holds the visitor's antiforgery token and notices,
and anything per user is never shared. Eviction is in this process: several instances need a shared output cache store
(`AddOutputCache` takes one) to evict for each other. It publishes under NativeAOT with no trim warnings (the Jot example was published with it and run).

### A resource there is one of

`/settings`, `/me`, a site's preferences: one record, no id. Use `Singleton` as the id and the entity needs no `Id` property:

```csharp
[Module("/settings")]
public sealed class SettingsModule : Module<Settings, Singleton, SettingsStore>
{
    protected override void Configure(ModuleBuilder<Settings, Singleton, SettingsStore> f)
    {
        f.Version(s => s.Version.ToString());
        f.Show.Use((store, _) => store.Get());
        f.Update.Use((store, _, next) => store.Save(next));
        f.Action("reset").Use((store, _) => store.Reset());
    }
}
```

The item's routes are the module's own: `GET` and `PUT /settings`, `POST /settings/reset`, and for a browser `GET /settings/edit` with its
form posting back to `/settings`. Everything else is the same as for any module: negotiation, the entity's rules, `ETag` and `If-Match`,
OpenAPI, the HTML pages, change feed and the typed routes (`SettingsRoutes.Show()` takes no id). The service call receives a `Singleton`,
which has nothing in it, and the `RequestContext`, which is how a `/me` finds the signed-in user. Do not declare `List` or `Create`:
a `POST` to the address is the form of the update. The generated client is not written for a singleton yet, and `Patch` is untested.
A name that ends in an `s` is not pluralised by the default pattern; name the route with `[Module("/prefs")]`.

### A list of what has no id

A search hit, a dashboard row or an audit entry has no `Id`, and needs none: declare only `List` and use `Singleton` as the id.

```csharp
[Module("/hits")]
public sealed class HitsModule : Module<Hit, Singleton, SearchService>
{
    protected override void Configure(ModuleBuilder<Hit, Singleton, SearchService> f) =>
        f.List.Query<SearchQuery>().UsePaged((s, query) => s.Search(query));
}
```

It is a module like any other for the list: the query record and its checks, paging and `Link` headers, sorting, the OpenAPI description,
`Accept` of JSON, HTML (a table whose rows have no link, since there is nothing to link to), CSV, markdown and an Atom feed, and server
caching. There is no `Show`, `Create` or any write, so those routes are not found. If one row can also be shown, give it a module with an
id of its own.

### An action on several rows

```csharp
f.Action("suspend").Bulk().Use((s, id) => s.Suspend(id));
```

`Bulk()` also offers an item action for many items: `POST /accounts/bulk/suspend` with an `id` field for each (a form) or
`{"ids": [1, 2, 3]}` (JSON), between 1 and 1000. Each is done on its own, in order, by the same call and with the same checks as
`POST /accounts/1/suspend` (the policy, `When`); an id that is not there, is not yours or is not possible now is left and the answer
says so. There is no all-or-nothing, which a service could not give. JSON answers
`{"done": 2, "of": 3, "left": [{"id": "99", "reason": "99 is not there."}]}`; a form goes back to the list with the same as a notice.
Every one done is published to the change feed. The default list page gets a checkbox for each row (they work without script) and a
"Suspend selected" button; a list page of your own reads the same `id` fields.

### Importing rows

```csharp
f.Create.Use((notes, note) => notes.Add(note));
f.Import.Use();                    // POST /notes/import
// f.Import.MaxRows(500).AcceptValid().Use();
```

`POST /notes/import` takes many rows in one request, as `text/csv` (the first line names the columns, in any order and case) or `application/x-ndjson` (one JSON object a line). Each row is read as the entity is,
checked by its rules (`ConstraintSet<T>`), and made by the module's own `Create` call, so the service runs for each. A CSV cell is turned into what its column's type
is by the app's own JSON types (numbers, booleans, dates, GUIDs, enums, text); an empty cell leaves the member at its default, and a member that is a record or a list cannot be a column (use NDJSON).

- **By default nothing is made unless every row is valid.** The answer is a `400` problem that names each bad row and member, `rows[2].name`, with the rule's message. A row whose `Create` is then refused by the service is a
  `409` that says how many rows before it were made: there is no transaction across rows, so what was made stays made.
- **`AcceptValid()`** makes the valid rows and answers `207` with `{"created": 2, "rejected": [{"row": 3, "errors": {"name": ["..."]}}]}`; with nothing rejected it is a `200` and `"rejected": []`.
- A request of another type is a `415`, an unknown column, an empty body, a body that is not UTF-8 or more than `MaxRows` (1000) rows is a `400`, a body over `MaxBytes` (1 MiB) is a `413`.
- Each row made is published to the change feed, so events, the cache and subscriptions see it. Who may import is what `Endpoint(e => e.RequireAuthorization("admins"))` says, since there is no item to ask a policy about; the
  route is not in the OpenAPI document. A module under a parent cannot import.

**A form on the list page.** With `AddHtml()` the default list page of a module that imports, and whose caller may create, has a file input and an Import button, posting `multipart/form-data` to `/import`.
The antiforgery token comes first in the form, as for every upload, and a post without it is a `400` page. The file is read as lines of JSON when its name ends in `.ndjson` or `.jsonl` (or its part says so) and as CSV otherwise;
the browser is then redirected back to the list with a message (`Imported 2 of 3 rows.` and the first rejected rows with their reasons), or shown the problem page, so nothing was made when a row is not valid.
Your own list page needs the same form: `enctype="multipart/form-data"`, the token first, a file input.

Not done: a downloadable CSV of the rejected rows; the `rejected` list has the rows' numbers and reasons.

### Seeding a development database

```csharp
f.Seed(50, i => new Note { Title = Seed.Text(i, 4), Author = Seed.Name(i), Email = Seed.Email(i) });
```

```csharp
var app = builder.Build();
await app.SeedAsync();   // before app.Run()
```

`SeedAsync()` calls the module's `Create` once for each index from 0 up to the count, through the service, so what the service does on
a create happens. In Development only: anywhere else it does nothing and returns 0. Each value is checked against the entity's rules
first and a seed that breaks one stops the run with the rule's message. Nothing is checked of policies, since nobody is signed in.
Make the value from the index and the same rows come every time; sampling a CsCheck generator with a seed taken from the index
(`gen.Sample(seed: ...)`) gives plausible data from the same constraints the module validates with. Seeding twice makes the rows twice,
so seed an empty database.

`Seed` has the small things a seed needs, each made from the index alone (no randomness, so the same rows on every machine and run, and nothing
to install): `Seed.Name(i)`, `Seed.Email(i)` (unique for each index, on `example.com`), `Seed.Text(i, words)`, `Seed.Number(i, min, max)`,
`Seed.Moment(i, from, to)` and `Seed.Pick(list, i)` for a list of your own, with a `salt` to tell two properties of one row apart. Values are
fixed once released: a change to them would change everybody's development data. Generating a whole entity from its rules is not offered in
Plumb itself, since that needs the reflection-based `Nullean.Entities.CsCheck`, a test-time package, in an app that is trimmed and AOT-clean.

### Seeing what was mapped

```csharp
app.MapModules();
app.MapInspector();   // /_plumb
```

In Development the app logs a table of the routes its modules mapped; `MapInspector()` serves the same as a page, `/_plumb` unless you
pass another pattern: each module with its methods, routes and who may call them (open, signed in, a policy, a role), and the
representations the app offers. Anywhere but Development it is not found. It is plain HTML with no script.

### An Atom feed

```csharp
f.List.Use(s => s.Published)
    .Feed("Articles", a => a.Headline, a => a.Published, a => a.Summary);
```

`Accept: application/atom+xml` (or `/articles.atom`, with `WithFormatsInTheAddress()`) answers the list as an Atom feed (RFC 4287):
one entry for each item, titled and dated by what you gave, with an absolute link to the item's address, and the newest date as the
feed's `updated`. Text is escaped and the control characters XML cannot hold are dropped. A browser still gets its page, and a
write or a problem asked for as Atom is answered as JSON would answer it. Pair it with `f.Sitemap` and `MapRobots`.

### Compression

```csharp
builder.Services.AddModules().AddJson().AddCompression();
```

`AddCompression()` answers JSON, HTML, problems and markdown with Brotli or gzip, by `Accept-Encoding`, with `Vary: Accept-Encoding`;
a client that names none, or `identity`, gets the answer plain. It is not on by default: behind a proxy or CDN that compresses
(most deployments) doing it twice only costs CPU. ASP.NET Core leaves compression off over HTTPS because a secret and text an
attacker can make the page repeat, compressed together, can leak (BREACH). Plumb's own answers do not mix them (antiforgery tokens
differ on every response, a JSON API holds no such secret), so it compresses over HTTPS too. A route that does hold one says
`Cache-Control: no-transform` or sets its own `Content-Encoding`, and is left alone. Event streams are not compressed.
Precompressed `.br` and `.gz` files for hashed assets are the assets package's to serve, and not done here.

### A query in a body

A list with several filters, or a long search, does not always fit an address, and a URL is written into logs. A list that has a
query record also answers the HTTP `QUERY` method, which is safe like `GET` but has a body:

```http
QUERY /notes
Content-Type: application/json

{ "q": "plumb", "sort": "-updated", "limit": 20, "tags": ["a", "b"] }
```

The members of the object are the record's members, read and checked by the same code as `GET /notes?q=plumb&...`, so the
answer, the paging and the `400` for a value that is not allowed are the same. A value is a string, a number, a boolean or an
array of them; a body that is not a flat object is a `400`, and one that is not `application/json` is a `415`. A `GET` of the list
says `Accept-Query: "application/json"`. It is an API route beside `GET`, since a form cannot send it, and it is not in the
OpenAPI document, whose versions before 3.2 have no `QUERY` operation.

## Hearing about changes

Plumb sees every write a module performs, so it says so. After a create, an update, a patch, a delete or an action succeeds
(never after one that is refused or fails), it publishes a `Change<T>`: the kind, the id, the item the call returned (none for a
delete), the action's name, who did it and when.

```csharp
// from a hosted service, which lives as long as the app
await foreach (var change in changes.For<Note>().Watch(stoppingToken))
    await index.UpdateAsync(change.Id, change.Item);

// or a callback, until disposed
using var audit = changes.For<Note>().Subscribe(c => log.WriteAsync(c));
```

`changes` is the `ChangeFeeds` service. A watcher sees changes from the moment it starts and nothing before, and one that cannot
keep up loses its oldest changes rather than slowing a write; a subscriber that throws is ignored. It is in this process: with
several instances each sees its own writes, so carry them further with a message bus from a subscriber.

For a page that updates by itself, `f.Events.Changes()` is the stream, with no code in the service: each created, updated or
acted-on item is an event, as JSON or, with `Fragment`, as HTML for htmx.

## Streams and files

A stream a browser can resume names its events: `.Id(item => item.Version.ToString())` sends an `id:`, and after a dropped
connection the browser asks again with `Last-Event-ID`, which the call reads as `request.LastEventId` to carry on from
there instead of losing what came in between. `.Name("note")` sends an `event:` name (a client listens with
`addEventListener("note", ...)`) and `.Retry(TimeSpan)` a `retry:` once at the start.

```csharp
f.Events.Use((notes, request, cancellation) => notes.Watch(since: request.LastEventId, cancellation)).Id(note => note.Version).Name("note");
```

A stream fed in memory only reaches clients of the instance that produced it: with several instances, feed `Watch` from
something they share (the database, Redis pub/sub).

```csharp
f.Events.Use((notes, cancellation) => notes.Watch(cancellation));            // GET /notes/events
f.Download("content").Use((files, id) => files.Find(id) is { } file ? Download.Stream(files.Open(file), file.Type, file.Name) : null);
f.Upload("attach").MaxBytes(5_000_000).UseAsync(async (files, id, upload, cancellation) =>
{
	await foreach (var part in upload.Files(cancellation))
		await files.Save(id, part.FileName, part.Content, cancellation);
	return true;
});
```

- **Events** are server-sent events, each item as JSON. `.Fragment(item => html)` sends HTML instead, for htmx. A quiet
  stream sends a `: keep-alive` comment every 15 seconds so a proxy does not cut it (`.Heartbeat(TimeSpan?)` changes it,
  `null` stops it), and `X-Accel-Buffering: no` keeps nginx from holding events back.
- **Downloads** are a stream, which answers range requests when it can seek, or `Download.Write`, which writes the
  response's pipe directly.
- **Uploads** are read as they arrive: `upload.Body` is the request's pipe, `upload.Files()` the parts of a multipart
  post. Past `MaxBytes` (30 MB by default) is a 413. In a host with HTML, anything a form could send needs the
  antiforgery token in the `RequestVerificationToken` header or as the form's first field, so that checking it does not
  read the upload into memory.

`.Form()` on an upload puts a form on the item's default page: a file input that posts `multipart/form-data` to the action, with the
antiforgery token as the form's first field, so the check does not read the file. The page the browser lands on afterwards is the item
(`303`), and a post without the token is a `400` page. Say it for an upload that reads `upload.Files()`; one that reads `upload.Body` is for a client that
sends the file alone, and is not offered. The form is shown only to someone the upload's `Authorize` and `When` allow.

```csharp
f.Upload("attach").Form().MaxBytes(5_000_000).UseAsync(async (files, id, upload, cancellation) => { /* ... */ return true; });
```

A file is not a property of the record: it is stored by the service, which gives the record the name or the id it keeps it under. A form that creates
a record together with a file, and the generated client, are not part of this.

Nothing here copies the body into memory on the way through. Deserialized strings are still allocated.

## Tools for agents (MCP)

A module is a typed, validated, documented set of operations, which is what an agent tool is. `MapMcp` serves the Model Context Protocol (Streamable HTTP, JSON
answers) for the modules the app chooses:

```csharp
app.MapMcp("/mcp", o =>
{
	o.ServerName = "shop";
	o.Instructions = "Widgets are the stock; create one before you take from it.";
	o.Include<WidgetsModule>();          // only what is named is offered; o.IncludeAll() for everything
}).RequireAuthorization();              // ask for a sign-in (cookie, API key, bearer) before anything, if the app wants
```

- **Tools** are `widgets_list`, `widgets_get`, `widgets_create`, `widgets_update`, `widgets_patch`, `widgets_delete` and each action (`widgets_take`; one that takes an input record takes it as `body`, with that record's schema). A
  write's `body` takes the entity's JSON schema, made from the type the app already serializes, so what an agent is told is what the module reads; a route's parameters are
  string arguments, and `query` carries a list's filters.
- **A call is the route's own request**, run by the same code: validation, `409`/`412`/`422` problems, idempotency, versions, `When` and per-item policies are the module's.
  A refusal comes back as a tool error whose text is the problem details, so an agent can read what to change; an unexpected exception comes back as `The tool failed.` and
  is logged, never with its message.
- **Who may call a tool is who may call its route**: the endpoint's authorization (`RequireAuthorization`, policies) is evaluated for the caller, a tool they may not use is not
  listed, and calling it is a tool error. The page-level per-item `Authorize` of a module is, as for the routes, checked inside the call.
- **`Origin` is checked**: a request from a browser page on another site is a `403` unless the app lists it in `o.AllowedOrigins`, which is how a page is kept from driving the
  server with the visitor's network position.

- **Resources** are what an agent reads without calling a tool, by an address: `plumb://widgets` is the list (`resources/list`), and `plumb://widgets/{id}` is one item (a
  template in `resources/templates/list`, read with `resources/read`, `application/json`). A read is the module's list or show route run for the caller, so
  its rules, policies and query defaults apply, and a module that is not included, an item that is not there and one the caller may not see all answer the same `-32002 Resource not found.`
  A resource is only listed for a caller who may read it. A module under another module's route (an id in its list's path) has none; its tools remain.

- **Subscriptions** are opt-in, `o.Subscriptions()`, because they need what a server that only answers does not: a session per client, kept in memory. `initialize` then answers with
  an `Mcp-Session-Id` (and `resources.subscribe: true`), the client sends it with `resources/subscribe` / `resources/unsubscribe` for an address, and opens a `GET` with
  `Accept: text/event-stream` and the same header: each create, update, patch, delete or action Plumb performs on that module in this process is a
  `notifications/resources/updated` for the item's address and the list's, on that stream. A subscription is only accepted for what the caller may read, is of the tenant that made it (an
  app with `WithTenants` tells a subscriber of its own tenant's writes only), and a session belongs to the user who started it; an unknown session is a `404`, which makes a client start again. `DELETE`
  ends a session. A notice carries the address and no data, so the client reads again. With several instances a client has to stay on one (as for a change feed); a slow client loses the oldest notices.

- **Prompts** are ready-made instructions a client shows its user, which the app declares: `o.Prompt("summarize", "Summarize a widget.", [new McpPromptArgument("id", "The widget's id.")], a => $"Summarize widget {a["id"]}.")`
  (`prompts/list`, `prompts/get`; without arguments, `o.Prompt(name, description, () => text)`). The answer is one user message; a missing required argument or an unknown prompt is `-32602`. A prompt is text the
  app wrote, not a route: nothing is read for it and no policy is applied, so put in it only what any client may see. The server says it has prompts only when it has some.

- **Downloads** are tools (`assets_content` for `f.Download("content")`, with the item's `id`), run by the download's own route, so its `When`, policy and `404` apply. Text (`text/*`, JSON, XML) is given as
  text; anything else as a `resource` with the file's `mimeType` and a base64 `blob`. The answer is one message held in memory, so a file over `o.MaxDownloadBytes` (1 MiB) is a tool error, refused as it is written
  and not after it is all read.
- **Uploads** are tools too (`assets_raw` for `f.Upload("raw")`, with `id`, `content` as base64 and an optional `contentType`, `application/octet-stream` otherwise), run by the upload's own route, so its `When`, policy,
  its own `MaxBytes` and the module's code apply. The file is sent as the body, as a client that sends one file does, so a multipart `Files()` upload sees none: its tool exists, and an agent's call reaches the module as a body
  that is not multipart. A file over `o.MaxDownloadBytes` (the same 1 MiB, in both directions) is a tool error. Like the route, a tool does not check that the item exists: the upload's code does, if it needs to.

Without `Subscriptions()` there are no sessions and no server-sent events (the transport allows a server that only answers). A tool call in an app with tenants is for the tenant of the request that makes it, and for none without one. Not tools: a download or upload larger than a message. I wrote the small JSON-RPC handler instead of taking `ModelContextProtocol.AspNetCore`: it keeps the library trim and NativeAOT clean without a dependency to check,
at the cost of what that SDK has beyond tools. It has not been run with a real agent.

## A store with nothing to write

For the first day of an app, and for tests, plain CRUD needs no service at all:

```csharp
builder.Services.AddSingleton(new MemoryStore<Note, int>(n => n.Id, (n, id) => n with { Id = id }).Seed(new Note { Id = 1, Title = "First" }));

public sealed class NotesModule : Module<Note, int, MemoryStore<Note, int>>
{
	protected override void Configure(ModuleBuilder<Note, int, MemoryStore<Note, int>> f) => f.UseMemoryStore();
}
```

`UseMemoryStore()` declares list, show, create, update and delete over the store; what is declared after it adds to those or replaces them (`f.Update.When(...)`,
an action, a policy). The store keeps insertion order, gives a new item an id of its own (it counts for `int` and `long`, makes a version 7 `Guid` and a
`string` of a Guid without dashes; any other id type takes a `newId`), ignores an id sent in the body, and is safe to share between requests. Register it
as a singleton: nothing is kept past the process.

It is the in-memory half of what #137 asks for. A store over SQLite or Postgres that writes its own table is not part of Plumb: it needs a data layer, a
migration story and a NativeAOT check of the driver on every platform, and is a decision for the project. When the data moves, give the module a service of its own.

## Services

`AddModules()` registers each module's service and, where there is exactly one implementation, what it takes, as scoped.
Anything you register first wins. A singleton of yours can only take singletons, so register those too:

```csharp
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>(); // takes an IIdSource
```

Say it on the class instead, and `AddModules()` registers it that way. This is also how a service that keeps state is
marked, which is what a scoped one loses with every request:

```csharp
[PlumbService(PlumbLifetime.Singleton)]   // Scoped (the default), Singleton, Transient, or External: yours to register
public sealed class NoteService { private readonly List<Note> _notes = []; }
```

Two build warnings guard the default. `PLMB017`: an interface the walk reaches has no single implementation, so nothing is
registered for it. `PLMB018`: a service registered as scoped keeps a collection in a field. Neither fires for a type your
own `AddSingleton`, `AddScoped` or `AddTransient` call names, or one marked `[PlumbService]`, which is how the warning is
answered either way.

A singleton of yours that takes a scoped service would keep the first request's instance for good. In `Development` the
host stops at start for that. Elsewhere Plumb checks when the host starts, and stops the app with the types named:

```text
A singleton takes a scoped service, which it would keep from the first request on:
  - ... Cannot consume scoped service 'Notes.IIdSource' from singleton 'Notes.InMemoryNoteStore'.
```

The check builds the container once more, with the framework's own validation, and creates nothing. It sees what
`ServiceDescriptor`s say. A singleton registered with a factory (`AddSingleton(sp => ...)`) is not looked into, and fails
only in `Development`, when the factory asks for the scoped service.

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

## Sitemap and robots

A public site made of modules offers its pages to search engines in one place. A module says what is in the sitemap, and the app
maps the files:

```csharp
f.Sitemap.Use((notes, cancellation) => notes.Published(cancellation)).LastModified(note => note.Updated);   // in the module

app.MapSitemap();                    // /sitemap.xml
app.MapRobots("/admin", "/api");     // /robots.txt: Disallow lines, and a Sitemap: line because MapSitemap() was called
```

The sitemap lists the module's list page and the page of each item `Use` yields, as absolute addresses from the request's
scheme, host and path base (and the prefix `MapModules("/site")` was given). `lastmod` is written only when `LastModified`
returns a value. Only a module whose route has no parameters of its own can declare `Sitemap`. A sitemap holds at most 50,000
urls: more are cut off and logged, and a larger site writes sitemaps of its own. Atom feeds of a list (#122) are not here yet.

## Choosing the representation in the address

`Accept` is how a client picks JSON or HTML, and a link, an address bar and a quick `curl` cannot set it. One call lets the
address do it:

```csharp
builder.Services.AddModules().AddJson().AddHtml().WithFormatsInTheAddress();
```

`/notes/1.json` and `/notes.html` then answer in that representation, whatever `Accept` says. The name is the subtype of the
media type (`json`, `html`, and whatever representation you add); an extension that names no representation is left in the
path. There is no `?format=` value, because it could clash with a query record of your own. It is off by default because an id
such as `report.json` would be taken for a format.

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
