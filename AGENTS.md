# Nullean.Plumb — contributor and agent conventions

Vertical slices for ASP.NET Core over a domain record and a plain service: `Nullean.Plumb` (modules, routes, JSON,
ProblemDetails, OpenAPI), `Nullean.Plumb.Html` (RazorSlices pages, forms, htmx, antiforgery) and `Nullean.Plumb.Assets`
(a frontend build embedded in the assembly and served). Rules come from
[Nullean.Entities](https://github.com/nullean/entities), consumed as a package.

## Build and test

`mise install` provides the toolchain: the .NET 11 SDK pinned in `global.json`, plus the net10.0 runtime, and Node for
the frontends of `examples/Jot/Jot.Web`, `examples/Split/Jot.Split.Api` and `examples/Club/Club.Web`, which a build of the solution builds.

```sh
mise run build     # clean + compile
mise run test      # build + every test project on every target framework
mise run pack      # build, pack the NuGet packages and validate them
mise run ci        # what CI's build job runs: test, pack and validate, then curb check
mise run docs      # build the docs-builder site with its theme and landing page, and serve it
mise run format    # format the repository with curb
mise run check     # formatting drift (curb) and workflow security checks (zizmor)
mise run release   # show the release draft; `mise run release publish` releases
./build.sh aot     # publish examples/Jot/Jot.Web, Jot.Split.Api and Club.Web NativeAOT, run them and send them requests
```

To sign in to `Jot.Web`, give it a GitHub OAuth app whose callback URL is `http://localhost:5000/signin-github`
(use the port it starts on):

```bash
GitHub__ClientId=<id> GitHub__ClientSecret=<secret> dotnet run --project examples/Jot/Jot.Web -f net11.0
```

## Layout

| Path | What |
|---|---|
| `src/Nullean.Plumb`, `.Html`, `.Proxy`, `.Auth`, `.Testing` | the packages (`.Proxy` forwards over YARP, `.Auth` signs users in, `.Testing` starts an app in memory for tests), `net10.0;net11.0`, trim/AOT clean |
| `src/Nullean.Plumb.Assets` | the package and the MSBuild targets (`build/`) that build and embed a frontend and the `PlumbStatic` files |
| `src/Nullean.Plumb.Templates` | `dotnet new plumb`: files only (the projects, a tests project, a CI workflow, a `Dockerfile`); `build/scripts/TemplateSmoke.fs` builds, tests and runs an app made from it and checks the workflow and `Dockerfile` |
| `src/*.SourceGenerators` | `netstandard2.0`, each packed into its package; `Discovery.cs` is compiled into the base and HTML ones |
| `examples/Jot/` | one app answering HTML and JSON, its pages enhanced by a Vite build; with GitHub configured, notes belong to who wrote them |
| `examples/Club/` | a members' directory for what Plumb does in the browser: validation, htmx, search and infinite scroll, default styles |
| `examples/Split/` | Jot's domain and services as shared modules, an API host with a Vite single-page app, and an HTML host |
| `examples/SingleFile/` | a whole app in one `.cs` file and its stylesheet, on the published packages rather than `src/`, cut off from the repository's build settings |
| `docs/`, `scripts/` | the site at plumb.nullean.net: docs-builder pages, `plumb-landing.html` (replaces the generated home page), `plumb-docs.css` (the theme, appended to the design system's `ds.css`) and `images/` (the mark and lockups, with animated variants for the header and landing page). `scripts/docs-finish.sh` applies the theme, header lockup, landing page and fonts after docs-builder; `mise run docs` and the workflows both run it |
| `tests/` | module behaviour, generator output and diagnostics, the example apps over HTTP (TUnit) |

## Non-negotiables

- **Trim and NativeAOT clean.** The library maps with the `RequestDelegate` overload only: ASP.NET's request delegate
  generator cannot see generic `Map…` calls in a library, nor calls another generator wrote. No reflection over app types.
- **Nothing is bound by name.** A module says which method each operation calls.
- **The HTML and base generators agree on how a module is found** (`Discovery.cs`), and the generator and runtime agree on
  how an entity is pluralised (`ModuleNames.Pattern`, `Discovery.Pattern`); a test holds the two together.
- **Warnings are errors.** No file-wide `#pragma warning disable`: a localised pair with a reason, or `NoWarn` in the
  project with a reason.
- **Test the tests**: break the code and see the suite fail.

## Known limits

- Jobs (`Module<TService>`, `docs/jobs.md`): the built-in engine is in-process over an `IJobStore`; only `InMemoryJobStore` ships, so one instance until a database store exists. A schedule missed while the app was down is not made up. `Concurrency` is per instance. A resource module starts jobs and does not declare them. `Starts`/`Async` exist on body actions only; `MapJobStatus` is hand-mapped, and a run is read by its owner (the user that started it) or by the `Authorize` policy. `JobDiscovery` in the generator reads `Configure` through the builder parameter's own name (an alias is not followed), and the registry re-checks at start what the generator checks at build.

- Forms edit strings, numbers, booleans, enums, dates and times, records made of those, and lists of either or of mixed
  record types. A list of strings with `[AllowedValues]` is one group of checkboxes, and so is a `[Flags]` enum. A single
  property of a base type or union is left off.
- Lists page by cursor; `Sort<TField>`, `?limit`, `Total` and a `Link` header are opt-in per query record. No filtering beyond the query record, the HTML list's sortable headers and numbered pager (`PageJump`) need the query record's `Sort` and a service whose cursor is a position, and the `Link` header is not in the OpenAPI document.
- `Patch` is a JSON Merge Patch of JSON bodies only: no `PATCH` for forms, no validate route, nothing in the HTML pages. A null clears a nullable member and keeps a nested dictionary entry as a null rather than removing the key. The typed client takes a `JsonObject`, not a typed patch.
- A dependency the app registers as a singleton needs its own dependencies registered as singletons: `AddModules()`
  registers what it finds as scoped. Outside `Development` a startup check (`ServiceLifetimeCheck`) stops the app and
  names the types; a singleton registered with a factory is not looked into. The generator cannot see the app's
  registrations, so there is no compile-time diagnostic.
- Telemetry (`Nullean.Plumb` source and meter, `Telemetry.cs`) wraps each operation's endpoint, so a request refused by middleware before it (authentication, authorization, rate limits) is not counted.
- The generated typed routes do not include the request's `PathBase`.
- Navigation links to a module's list and breadcrumbs name a parent record by the route's value (its id), not its title. A nest is found by the pattern: `/baskets/{basket}/lines` is under the module whose pattern is `/baskets`, when that module's id is one value.
