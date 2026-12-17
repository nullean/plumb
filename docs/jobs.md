---
navigation_title: Jobs
---

# Jobs

Work that no request starts, declared next to the code it calls: a nightly purge, a welcome mail, an export the user waits for. A module
names the job, the code runs it, and Plumb runs it in the app, one run at a time across instances, with retries, timeouts, telemetry and a
record of every run that the status route and the inspector read. Trim and NativeAOT safe.

```csharp
public sealed class NoteJobs : Module<NoteService>
{
	protected override void Configure(ModuleBuilder<NoteService> f)
	{
		f.Schedule("purge-archived", CronExpression.Daily(hour: 3))
			.Use(notes => notes.RemoveArchived())
			.Retry(3, Backoff.Exponential(TimeSpan.FromSeconds(30)))
			.Timeout(TimeSpan.FromMinutes(5));
	}
}
```

```csharp
builder.Services.AddModules().AddJson(AppJson.Default).AddJobs();
```

`AddModules()` is generated and finds the module, registers `NoteService` as it does for any module, and writes the typed keys.
`AddJobs()` adds the engine that runs them. A module that declares jobs while `AddJobs()` is missing logs a warning at start.

## What a module declares decides what it is

`Module<TService>` is a module with no record: it declares what it does through `ModuleBuilder<TService>`, and the service it names answers
it. Beside it, `Module<T, TId, TService>` is the slice over a record, with its routes. There is no job base class: a module is a job module
because of what `Configure` calls.

Each method on `f` names **what the caller gets back**, so the choices show in IntelliSense and a reader needs no chain to know the shape:

| On `f` | Who starts it | The caller gets | Start returns |
|---|---|---|---|
| `f.Schedule(name, cron)` | the clock | nothing | |
| `f.FireAndForget(name)` | code, no input | nothing back | `JobHandle` |
| `f.FireAndForget<TIn>(name)` | code, with an input | nothing back | `JobHandle` |
| `f.Background<TIn, TOut>(name)` | code | status, then a result | `JobHandle<TOut>` |
| `f.Background<TIn, TStatus, TOut>(name)` | code | status with typed progress, then a result | `JobHandle<TStatus, TOut>` |

```csharp
// nothing in, nothing back
f.FireAndForget("reindex").UseAsync((notes, run) => notes.ReindexAsync(run.Cancel));

// an input, nothing back
f.FireAndForget<WelcomeMail>("welcome").UseAsync((notes, mail, run) => notes.SendAsync(mail, run.Cancel));

// an input and a result: start, then status, then result
f.Background<ExportRequest, ExportFile>("export")
	.UseAsync((notes, request, run) => notes.BuildAsync(request, run.Cancel))
	.Concurrency(2);

// the same, reporting how far it is
f.Background<ImportRequest, ImportProgress, ImportSummary>("import").UseAsync(async (notes, request, run) =>
{
	await foreach (var done in notes.ImportAsync(request, run.Cancel))
		await run.Report(new ImportProgress(done.Rows, done.Total));
	return notes.Summary();
});
```

`run` is the `JobContext`: `Id`, `Job`, `Attempt` (from 1), `ScheduledFor` and `Cancel`, a token that is cancelled when the job is cancelled, times out or
the app stops. For a job with a status it is a `JobContext<TStatus>` with `Report(status)`.

The **name** is a string literal of lower-case words and dashes (`"purge-archived"`): the generator reads it ([PLMB023](diagnostics.md#plmb023)),
and a name used twice in a module is an error ([PLMB024](diagnostics.md#plmb024)). Inputs, statuses and results are serialised with the app's JSON
options, so they have to be in the `JsonSerializerContext` you pass to `AddJson()`; one that is not is [PLMB005](diagnostics.md#plmb005).

### Options of a declaration

| | |
|---|---|
| `.Retry(attempts, backoff)` | tries a failing job up to `attempts` times in all, waiting by `backoff` between them. One attempt unless said. |
| `.Timeout(limit)` | cancels an attempt that takes longer; it counts as a failed attempt |
| `.Concurrency(max)` | at most `max` runs of this job at once on one instance (jobs code starts) |
| `.TimeZone(id)` | the zone a schedule's times are in; UTC unless said |
| `.AllowOverlap()` | starts a schedule's time even when its last run is still going |

`Backoff.Fixed(wait)` waits the same each time; `Backoff.Exponential(initial, factor: 2, max: 1 day)` grows and stops at a cap.

A job fails **permanently**, with no attempt after it, when its code throws `JobProblemException(title, detail)`. The title and detail are
written for the caller: they are what the status shows. Any other exception is a failed attempt, retried while attempts remain, and its message is
kept out of the record (it goes to the log): the record names only the exception type.

## Schedules

```csharp
f.Schedule("digest", CronExpression.Weekly(DayOfWeek.Monday, hour: 8)).TimeZone("Europe/Amsterdam").UseAsync(...);
f.Schedule("poll", CronExpression.EveryMinutes(5)).Use(...);
f.Schedule("report", "30 6 * * MON-FRI").Use(...);                 // the same thing as cron text
```

`CronExpression` is a small immutable value, with factories for the common cases and a parser for the rest:

| | cron |
|---|---|
| `EveryMinutes(n)` | `*/n * * * *` |
| `Hourly(minute = 0)` | `minute * * * *` |
| `Daily(hour, minute = 0)` | `minute hour * * *` |
| `Weekdays(hour, minute = 0)` | `minute hour * * 1-5` |
| `Weekly(day, hour, minute = 0)` | `minute hour * * day` |
| `Monthly(day, hour, minute = 0)` | `minute hour day * *` |
| `Parse(text)`, `TryParse(text, out value, out error)` | five fields: minute, hour, day of month, month, day of week |

Fields take `*`, numbers, lists (`1,15`), ranges (`8-18`), steps (`*/5`, `10-50/10`, `5/20`), and names (`JAN`, `MON-FRI`); 7 is Sunday.
`?`, `L`, `W` and `#`, and a seconds field, are refused with a message that names the field. When both day of month and day of week are restricted, a time
matching **either** fires, as in cron. `ToString()` gives the normalised text.

`Next(after, zone)` and `Occurrences(from, zone)` give the times, in the zone, and the result is an instant:

- a local time that does not exist (the clock jumped over it) fires once, at the end of the gap;
- a local time that happens twice fires once, at its first occurrence, unless the hour field is `*`: an every-hour or every-half-hour schedule keeps
  firing through the repeated hour.

A literal cron (`"0 3 * * *"` or `CronExpression.Parse("...")`) that cannot be read stops the build ([PLMB025](diagnostics.md#plmb025)); one that is not a
literal stops the app at start, naming the job.

**A time missed is not made up.** The first time of a schedule is the first one after the app started. If several times passed together (the app was
busy, the clock moved), one run starts for the latest of them. A time whose last run is still going is skipped for good, unless `.AllowOverlap()`.

**One instance fires it.** Each time of a schedule is claimed in the store by `(module, job, scheduled time)`, so of any number of instances over one
store, exactly one starts that run.

## Starting jobs, following runs

A job code starts is started with `IJobs`, and the key the generator wrote for it:

```csharp
public sealed class ReportEndpoints(IJobs jobs)
{
	public async Task<JobRunId> Start(ExportRequest request)
	{
		var run = await jobs.Start(NoteJobsKeys.Export, request, after: TimeSpan.FromMinutes(1));   // JobHandle<ExportFile>
		var state = await run.Status();     // Pending | Running | Retrying | Succeeded | Failed | Cancelled, Attempt, Problem
		var file = await run.Result();      // waits for the run to end; throws JobFailedException when it did not succeed
		return run.Id;
	}
}
```

Nothing is passed by name: `NoteJobsKeys.Export` is a generated `JobKey<ExportRequest, ExportFile>` for the module's `f.Background<ExportRequest, ExportFile>("export")`,
so the input is checked where you give it and what comes back has the job's own types. The generator writes one `{Module}Keys` class per module of jobs,
named after the job (`"export-file"` is `ExportFile`).

| | |
|---|---|
| `Start(key, [input], after:, owner:)` | records a run and returns its handle. `after` is a delay; `owner` is who started it |
| `run.Id` | a `JobRunId`, a string that is safe to keep and to put in a URL |
| `run.Status()` | how the run is now; with a `TStatus`, the last thing the job reported |
| `run.Result()` | for `Background` jobs: waits, then the result |
| `run.Wait()` | for `FireAndForget` jobs: waits until the run ends |
| `run.Cancel()` | a run that has not started never will; one that is running has its `Cancel` token cancelled |
| `jobs.Get(key, id)` | the handle of a run started before, from the id you kept |
| `jobs.Find(id)`, `jobs.List(query)` | the run record, whatever its job, and runs newest first by cursor |

A schedule can be started outside its times with `Start` too (when it takes no input).

## Answering `202 Accepted`: actions that start jobs

An action of a resource module can hand its work to a job and answer at once. `Starts` always does; `Async` keeps the call and offers the job to clients that ask.

```csharp
protected override void Configure(ModuleBuilder<Dossier, Guid, DossierService> f)
{
	// always a job: 202, and the client follows Location
	f.Action<ExportRequest>("export").Starts(NoteJobsKeys.Export);

	// the call, unless the client sends  Prefer: respond-async
	f.Action<ExportRequest>("export-now").Use((s, id, request) => s.Export(request)).Async(NoteJobsKeys.Export);
}
```

The body is read and validated as for any action, then the job is started with it and the request answers:

```http
HTTP/1.1 202 Accepted
Location: /jobs/0194...
Retry-After: 2
Preference-Applied: respond-async

{"id":"0194...","status":"pending","location":"/jobs/0194..."}
```

A `FireAndForget` job answers `202` with no `Location` and no `Retry-After`: there is nothing to follow. `Prefer: respond-async` is read as a list of
tokens (`return=minimal, respond-async; wait=5` asks for it); only an action that declares a job honours it, and an answer that took it says so with
`Preference-Applied`. The same `Idempotency-Key` answers the same `202` and the same run. A browser that posts a form is redirected (`303`) to the status page.
The OpenAPI document gets a `202` for the action (and keeps the `200` of an `Async` one).

### Following the run: `MapJobStatus`

```csharp
app.MapModules();
app.MapJobStatus("/jobs").Authorize("ops");   // the policy is optional
```

| Route | Answers |
|---|---|
| `GET /jobs/{id}` | `200` with `status`, `attempt`, times, the last `progress` the job reported and `links`; `Retry-After: 2` while it goes on. A `Background` run that succeeded answers `303` to `/jobs/{id}/result`; a failed or cancelled one a `200` with its `problem`. A browser (`Accept: text/html`) gets a page that polls itself every 2s (`hx-trigger`, with a `<meta refresh>` where there is no htmx) |
| `GET /jobs/{id}/result` | the stored result as JSON; `409` while the run has not succeeded |
| `DELETE /jobs/{id}` | `204` cancels; `409` when the run has ended |
| `GET /jobs` | the runs of the signed-in user, newest first; `?job=`, `?status=`, `?limit=`, `?cursor=`; `404` for nobody |

Who may read a run: the action records the user that started it (the name identifier claim, else the identity name). Everybody else gets a `404`,
so the existence of a run is not told, unless they satisfy the policy given to `Authorize`, which reads, lists and cancels every run. A run
started with nobody signed in is read by whoever holds its id. `MapJobStatus` must be called: an action that starts a job without it throws at the
request, naming the call to add, and starts nothing. The routes are hand-mapped (not discovered) and are left out of the OpenAPI description.

## The run record and the store

Every run is a `JobRun` in an `IJobStore`: the module, the job, status, attempt, when it was scheduled, started and finished, the input and result as JSON,
the last progress, the problem when it failed, who owns it, and which instance holds it. The record is Plumb's whatever runs the job, so the status route,
the inspector and `run.Status()` read the same thing.

```csharp
builder.Services.AddSingleton<IJobStore, MyJobStore>();    // before AddJobs(); the default is InMemoryJobStore
```

`InMemoryJobStore` is correct for one instance and for tests, and its runs go with the process. A store behind a database implements `IJobStore` and, for the
built-in engine, `ILeasingJobStore`, which adds what several instances need:

- `TryClaimFire`: record a time of a schedule unless it was recorded already (a unique key), and unless the last run is still going and overlap is off;
- `TryClaimNext`: take the next run that may start, atomically, as running for a lease;
- `Heartbeat` and `TryUpdate`: extend the lease and write the run, only while this instance still holds it.

`JobStoreContract` in the tests is the suite every store must pass: inherit it, return your store, and run it.

## The engine

`InProcessJobEngine` comes with the package: workers in the app over the store. It looks for work every `Poll` (and at once when a job is started), runs
at most `Workers` runs at a time, holds each run by a **lease** that a heartbeat renews, and when an instance dies the lease runs out and another instance
takes the run: the attempt it made counts, and a run with no attempts left fails with a problem that says it was lost.

```csharp
builder.Services.AddModules().AddJson(AppJson.Default).AddJobs(o =>
{
	o.Workers = 8;                       // runs at once on this instance (4)
	o.Poll = TimeSpan.FromSeconds(1);    // how often to look for work
	o.Lease = TimeSpan.FromSeconds(30);  // how long a worker's hold lasts without a heartbeat
	o.Retain = TimeSpan.FromDays(7);     // how long finished runs are kept; null keeps them
	o.Run = false;                       // an instance that starts jobs and leaves running them to another
});
```

`IJobEngine` is the seam under it: *when and where work runs*. The declaration (`Schedule`, `Retry`, `Timeout`, ...) is neutral and the engine says what it can
do (`Capabilities`), so a job asking for what the engine cannot do stops the app at start and names the job. Engines that hand the work to an
established tool (Quartz.NET, Wolverine, MassTransit, NCronJob: the permissively licensed ones) implement it and keep the record in the same store.

## Observability

Each attempt is a span `plumb.<module>.job.<name>` (the `Nullean.Plumb` `ActivitySource`) with the module, the job, the attempt and the outcome, counted in
`plumb.jobs` and timed in `plumb.job.duration`. The outcome is one of `succeeded`, `failed`, `retry`, `timeout`, `cancelled`, `released` and `lost`. Tags
never carry a run id, an input or a message. Retries, giving up, a lost lease and an engine that failed are logged with the module and job.

## Testing

Run jobs deterministically, with a clock the test moves; nothing runs between calls.

```csharp
await using var host = await PlumbHost.StartAsync(
	b =>
	{
		b.Services.AddSingleton<TimeProvider>(clock);        // a FakeTimeProvider
		b.Services.AddModules(m => m.Add<NoteJobs>()).AddJson(AppJson.Default).AddJobs(o => o.Run = false);
	},
	app => app.MapModules());

var run = await host.Jobs.Start(NoteJobsKeys.Export, new ExportRequest("notes"));
await host.RunJobsAsync();                       // fires what is due, runs what may start, waits for it
(await run.Result()).Name.Should().Be("notes");

clock.Advance(TimeSpan.FromHours(24));
await host.RunJobsAsync();                       // the schedules that came due ran
```

See [Testing](testing.md). Plumb's own tests put CsCheck properties over `CronExpression`, `Backoff` and the store's claim rules.

## Known limits

- The built-in engine's multi-instance guarantees hold over a store that implements `ILeasingJobStore`; `InMemoryJobStore` is one process. A store over
  SQLite or Postgres comes with the persistence work; until then supply one, or accept one run per instance.
- A time of a schedule missed while the app was down is not run on start.
- `Concurrency` limits runs on one instance, not across instances.
- Jobs are declared by `Module<TService>`; a resource module (`Module<T, TId, TService>`) starts jobs but does not declare them yet.
- `Starts` and `Async` are on actions that take a body (`f.Action<TInput>`); the other action kinds do not start jobs yet. Typed clients do not follow `Location`, and there is no webhook on completion.
- Cron has five fields, in the zone of the schedule; `L`, `W`, `#`, `?` and seconds are not read.
