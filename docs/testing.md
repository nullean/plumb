---
navigation_title: Testing
---

# Testing

`dotnet add package Nullean.Plumb.Testing`

Tests for Nullean.Plumb apps: starts one module or the whole app in memory, hands
out the generated typed client, and asserts on problem details and on `422` form messages. It has no test framework
dependency: its assertions throw `PlumbTestException`, which xUnit, NUnit, MSTest and TUnit all report as a failure.

## The whole app

`PlumbHost.ForApp<T>()` starts the app from its own `Program.cs` on `WebApplicationFactory`, with nothing listening on a
port. `T` is any type of the app's assembly; with top-level statements, add `public partial class Program;`.

```csharp
await using var host = PlumbHost.ForApp<Program>(services =>
{
	services.AddSingleton<IClock>(new FakeClock());   // replaces what the app registered
});
var notes = host.Typed((http, json) => new NoteClient(http, json));

var refused = await PlumbAssert.RefusedAsync(() => notes.CreateAsync(new Note { Title = " " }));

refused.ShouldHaveStatus(HttpStatusCode.BadRequest).ShouldHaveError("title", "A note needs a title.");
```

## One module

`PlumbHost.StartAsync` takes the services and the mapping, written as `Program.cs` writes them, so a test registers only
the modules and services it needs.

```csharp
await using var host = await PlumbHost.StartAsync(
	builder =>
	{
		builder.Services.AddSingleton<NoteService>();
		builder.Services.AddModules().AddJson().AddHtml();
	},
	app => app.MapModules());
```

## What a host gives

| | |
|---|---|
| `host.Client` | an `HttpClient` over the server. It does not follow redirects. |
| `host.Typed(...)` | a generated client over that `HttpClient`, with the app's JSON options |
| `host.Service<T>()` | a service of the app, to arrange a test with and to check what it did |
| `host.SendAsync(...)`, `host.PageAsync(...)` | a request, or a page as a browser asks for it |
| `host.PostFormAsync(path, from, fields)` | reads the form at `from`, posts it to `path` with its antiforgery token and cookie |
| `host.PostFilesAsync(path, from, fields, files)` | the same as `multipart/form-data`, for a form with a file input |
| `host.Jobs`, `host.RunJobsAsync()` | starts [jobs](jobs.md#testing), and runs what is due and waits for it; nothing runs between calls |

## Assertions

```csharp
// a call of a generated client that the module refuses
var refused = await PlumbAssert.RefusedAsync(() => notes.CreateAsync(new Note()));
refused.ShouldHaveStatus(HttpStatusCode.BadRequest).ShouldHaveError("title");

// problem details of a raw request
using var response = await host.SendAsync(HttpMethod.Post, "/notes", json: "{}");
var problem = await response.ReadProblemAsync(HttpStatusCode.BadRequest);
problem.ShouldHaveError("title", "A note needs a title.");

// a form the page refuses: 422, with the messages by the id of the field
var form = await host.PostFormAsync("/notes", "/notes/new", ("Title", " "));
form.ShouldBeRejected("title", "A note needs a title.");
// and one that goes through: 303 to the new note
(await host.PostFormAsync("/notes", "/notes/new", ("Title", "Fine"))).ShouldRedirect();
```

JSON messages are keyed by the name in the body (`title`); messages on a page by the id of the field (`title`, and
`lines-sku` for `Lines[0].Sku`). A message that belongs to no field, such as a rule about the whole record, is under the
empty string on a page. `FormResponse.Errors` and `FormResponse.Html` give the rest.

Each host has services of its own, so tests do not share state; dispose it at the end of a test.

## Conformance: a module against what it says of itself

```csharp
await using var host = await PlumbHost.StartAsync(b => { /* services */ }, app => app.MapModules());

await ModuleConformance.RunAsync(host, "/notes", new Note { Title = "A note", Body = "Text" }, o =>
{
	o.Versioned = true;    // the module declares f.Version(...)
	o.Idempotent = true;   // its create is .Idempotent()
});
```

Give it a value the module accepts and where the module is mapped, and it runs the checks every module should pass, so an app does not write them for each
one. It throws `PlumbTestException` listing each check that failed (`CheckAsync` returns the report instead, with what passed and what was skipped):

| Check | What it asks of the module |
|---|---|
| a valid create | `201` with a `Location` |
| read back | what was created reads back as it was sent (`id` is the server's; add others to `o.ServerSet`) |
| `Accept` | a type it cannot answer is a `406` |
| a missing id | a `404` (`o.MissingId` says which id) |
| bodies that are not JSON | not JSON, broken and empty bodies are each refused with a 4xx |
| hostile values | each property in turn sent `null`, `""`, blank, `-1`, `0`, a number past `int`, `1e400`, a fraction, a boolean, arrays, an object, a NUL, markup and SQL, **and 25 made-up values** (below): never a `5xx` (not an answer, not an exception the server lets through), and a refusal is problem details |
| stale `If-Match` | with `Versioned`, an update with a stale version is a `412` |
| `Idempotency-Key` | with `Idempotent`, the same key twice makes one item |
| `PATCH` | an empty merge patch is accepted (a versioned module's `428` is too), no value of any property makes a `5xx`, and a patch sent as `application/json` is no `5xx` while one sent as XML, plain text or a form is a `4xx`; skipped when the module has no patch |
| a policy | with `Protected`, the host's client is not signed in and create, list, read, replace, change and delete must each be a `401` or `403` |

A module with no create has what depends on it listed as skipped, not failed. The values are made from your sample as JSON, so nothing looks inside the
type and it stays trim and AOT clean.

**Made-up values.** Besides the fixed ones, `ConformanceOptions.Generated` (25 by default, 0 for none) sends each property values made from `ConformanceOptions.Seed`: strings up to 70,000
characters of quotes, control characters, lone surrogates (`\ud800`), right-to-left marks and combining marks, numbers at the edge of every integer and float type, and arrays and
objects nested up to 40 deep. The seed is fixed by default, so the suite does not fail on some days only; a failure names it (`… answered 500 (seed 20260101)`), and a new number looks
further. `ModuleConformance.Made(seed, count)` is the list, for your own tests. Adding these found a real bug in Plumb: a PATCH whose string held a lone surrogate was a `500`
(System.Text.Json throws an `InvalidOperationException`, not a `JsonException`, when such a string is read); it is a `400` now, and so is it on the routes that read a body by hand (bulk actions, `QUERY`, MCP, CSP reports and web vitals), where it was a `500` too. `Protected` is for a module that is entirely behind a policy: test one that is
only partly with your own requests. The conformance run does not generate values from your entity's own rules, because the test host does not hand it the module's declarations; a patch is not checked for the value it makes, only that it does not fail. For the rules, write the property in your own test with [`Nullean.Entities.CsCheck`](https://github.com/nullean/entities): a value of the entity made from its type, sent to the module, and the answer held against the same `ConstraintSet` the app validates with.

```csharp
await GenAuto.Of<Widget>(AutoMode.Mixed).SampleAsync(async widget =>
{
	var errors = host.Service<ConstraintSet<Widget>>().Validate(widget, TimeProvider.System).Count(v => v.Severity == Severity.Error);
	using var response = await host.Client.PostAsJsonAsync("/widgets", widget, Json.Default.Widget);

	response.StatusCode.Should().Be(errors == 0 ? HttpStatusCode.Created : HttpStatusCode.BadRequest);
}, iter: 150, threads: 1);   // threads: 1, because the host's store is shared
```

Take the set from the host, not from a `static` on the type: the app's set also holds the rules its attributes declare. `AutoMode.Mixed` makes both kinds of value, so assert that the sample held both (this repo's `RuleFuzzTests` does).
