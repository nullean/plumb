# Nullean.Plumb.Testing

Tests for [Nullean.Plumb](https://github.com/nullean/plumb) apps: starts one module or the whole app in memory, hands
out the generated typed client, and asserts on problem details and on `422` form messages. It has no test framework
dependency: its assertions throw `PlumbTestException`, which xUnit, NUnit, MSTest and TUnit all report as a failure.

Add it to a test project:

```sh
dotnet add package Nullean.Plumb.Testing
```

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

## Jobs

`host.Jobs` starts jobs by the typed key of their module, and `await host.RunJobsAsync()` fires what is due and runs what may start, then waits for it, so a test
says when work happens. Say `AddJobs(o => o.Run = false)` in the test app so that no worker races it, and replace `TimeProvider` with a `FakeTimeProvider` to
move time.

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
