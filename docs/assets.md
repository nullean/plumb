---
navigation_title: Frontend assets
---

# Frontend assets

A frontend for a {{product}} app, inside its assembly. The build runs
Vite (or anything else that writes a folder of static files), embeds what it wrote, and the app serves it from there, so a
NativeAOT publish is still one binary. Trim and NativeAOT safe. The package is
`Nullean.Plumb.Assets`.

```xml
<PropertyGroup>
  <PlumbFrontendRoot>frontend</PlumbFrontendRoot>  <!-- has package.json; builds into frontend/dist -->
</PropertyGroup>
```

```csharp
builder.Services.AddModules().AddJson().AddAssets();

app.UseAssets();        // the built files
app.MapModules("/api");
app.MapSpa();           // single-page apps: index.html for the routes the browser owns
```

## Vite

```ts
export default defineConfig({
	build: { manifest: true },                             // says which files carry a hash
	server: { proxy: { '/api': 'http://localhost:5280' } } // npm run dev, next to dotnet run
})
```

## RazorSlices pages

With [HTML pages](html.md), name the entry points and every page loads
them. The tags go into `@Model.Head`, so a layout does not change.

```csharp
builder.Services.AddModules().AddHtml().AddAssets(a => a.Entry("src/main.ts"));
```

```ts
export default defineConfig({
	build: {
		manifest: true,                               // how a page finds the built files
		rolldownOptions: { input: 'src/main.ts' },    // there is no index.html
	},
})
```

An entry gets its stylesheet, the styles of what it imports, a `modulepreload` for shared chunks and its module script.
An entry the build does not have stops the app at start.

Keep the pages working without JavaScript and enhance them. A custom element wakes up wherever its markup appears,
fragments htmx swaps in included:

```ts
import 'htmx.org'
customElements.define('char-count', class extends HTMLElement { connectedCallback() { /* ... */ } })
```

## Working on the frontend

In Development, two things work without rebuilding the app.

**A build that watches.** A Debug build records where the frontend builds into, and the app serves that folder ahead of
what is embedded. Pages reload themselves when it changes.

```bash
npm run watch                                  # in the frontend folder
PlumbFrontendSkipBuild=true dotnet watch       # in the project
```

`PlumbFrontendSkipBuild` keeps a `dotnet` build from building the frontend over what Vite is watching.

**Vite's dev server**, for hot reload. A single-page app needs no setting: browse Vite and let it proxy `/api` to the app.
For RazorSlices pages, browse the app and tell it where Vite is, in `appsettings.Development.json` or:

```bash
Assets__DevServer=http://localhost:5173 dotnet run
```

```ts
server: {
	origin: 'http://localhost:5173',             // urls inside the sources point back at Vite
	cors: { origin: 'http://localhost:5280' },   // the app's origin
}
```

Plumb writes the `@vite/client` tag and the entries. React's fast refresh also needs the preamble script from
`@vitejs/plugin-react`, which Plumb does not write.

## Types of the API for the frontend

The generated client (`[GenerateClient]`) is C#. A TypeScript frontend gets its types from the OpenAPI document the app already serves (`AddOpenApi()` and `MapOpenApi()`, at `/openapi/v1.json`):

```bash
dotnet run --project Acme.Api &                         # or an app that is already running
npx openapi-typescript http://localhost:5280/openapi/v1.json -o frontend/src/api.d.ts
```

```ts
import type { components, paths } from "./api";
type Note = components["schemas"]["Note"];
type Notes = paths["/api/notes"]["get"]["responses"]["200"]["content"]["application/json"];
```

I ran this against `examples/Split`'s API: `openapi-typescript` 7.13 read its document (OpenAPI 3.2), wrote `Note`, `ProblemDetails` and a type for each route and operation, and `tsc --strict` accepted a file that used them. Install it as a development dependency of the frontend (`npm i -D openapi-typescript`) and add a script that runs it.

### Without a running app

`Microsoft.Extensions.ApiDescription.Server` writes the document as part of the build: it starts the app's host without listening, asks it for the document and stops. Reference it, say where the file goes, and the types need no server:

```xml
<PropertyGroup>
  <OpenApiGenerateDocuments>true</OpenApiGenerateDocuments>
  <OpenApiDocumentsDirectory>$(MSBuildProjectDirectory)/frontend</OpenApiDocumentsDirectory>
  <OpenApiGenerateDocumentsOptions>--file-name openapi</OpenApiGenerateDocumentsOptions>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Microsoft.Extensions.ApiDescription.Server" PrivateAssets="all" />
</ItemGroup>
```

```json
"scripts": { "types": "openapi-typescript openapi.json -o src/api.d.ts" }
```

`dotnet build` writes `frontend/openapi.json`; `npm run types` turns it into `frontend/src/api.d.ts`. `examples/Split` does exactly this (both files are git-ignored, as they come from the build). I ran it there on .NET 11: the build wrote the document with the five `/api/notes` routes, `openapi-typescript` 7.13 wrote 503 lines, and `tsc --strict` accepted code that used `Note` and the list response, and refused a member `Note` does not have.

`PlumbFrontendRoot` runs no such step: Plumb does not run `npm run types` for you, because which generator, and whether to commit its output, is yours to choose. Run it after the build, or from a script that does both.

What the document leaves out, the types leave out: the `/import` route, downloads, events and the `HEAD` routes are not in it (see [modules](modules.md)). The types say what a request and a response look like; they do not check a
rule such as a length, which the server's `400` carries.

## Files your code reads

For a file the code reads itself, such as a stylesheet written inline, an image a mail carries or a SQL script, list it:

```xml
<ItemGroup>
  <PlumbStatic Include="notes.css" />
  <PlumbStatic Include="images/**/*.png" />
  <PlumbStatic Include="../shared/logo.svg" Link="images/logo.svg" />  <!-- outside the project: Link names it -->
</ItemGroup>
```

Each file is built into the assembly and named after its path, so a renamed or missing file fails the build:

```csharp
using Nullean.Plumb.Assets;

Static.NotesCss.ReadString();       // the text, read once and kept
Static.ImagesLogoSvg.OpenRead();    // a new stream of the bytes
Static.ImagesLogoSvg.ContentType;   // image/svg+xml, from the extension
```

`Static` is internal to the project that lists the files. Nothing serves them unless the app does. This needs no
frontend and no Node. These files are not the frontend's: `PlumbFrontendRoot` embeds and serves what Vite writes.

A [file-based app](https://learn.microsoft.com/dotnet/core/sdk/file-based-apps) has properties and no items, so it
separates the paths with `;`:

```csharp
#:package Nullean.Plumb.Assets@<version>
#:property PlumbStaticFiles=notes.css;logo.png
```

## The build

`npm ci` runs when `package.json` or the lock file changes, `npm run build` when something in the frontend folder or a
`.cshtml` of the project does. Both run as part of `dotnet build`, so a build and the tests need Node.

| Property | Default | |
|---|---|---|
| `PlumbFrontendRoot` | | the folder with `package.json`; nothing happens without it |
| `PlumbFrontendOutput` | `dist` | where the frontend builds into, under that folder |
| `PlumbFrontendInstallCommand` | `npm ci` | |
| `PlumbFrontendBuildCommand` | `npm run build` | |
| `PlumbFrontendSkipBuild` | `false` | embed what is already there, for a CI job that built it; fails if nothing is |
| `PlumbFrontendDependsOn` | | targets to run first, `MinVer` to pass its version on |

The command sees the project's version as `PLUMB_APP_VERSION`. Add `PlumbFrontendInput` items for files outside the
folder that the frontend reads. Source maps are embedded in Debug builds only.

## What is served

| Request | Answer |
|---|---|
| A file with a hash in its name (`assets/main-BkH3sdQa.js`) | kept by the browser for a year |
| The same, when it is text (`.js`, `.css`, `.svg`, `.json`, `.html`, `.map`, ...) and the browser sends `Accept-Encoding` | Brotli, else gzip, with `Vary: Accept-Encoding` |
| Any other file | revalidated every time (`no-cache`, `ETag`) |
| A GET that accepts `text/html`, has no file extension and is not under `/api` | `index.html`, from `MapSpa()` |
| Anything else that is not there | 404 |

Without a Vite manifest only a hex hash (`main.3f2a9c1b.js`) is recognised. Say otherwise with `Immutable`.

```csharp
.AddAssets(a =>
{
	a.RequestPath = "/app";                       // serve under a prefix; Vite's `base` has to agree
	a.Assembly = typeof(SomethingThere).Assembly; // the frontend is embedded in a library
	a.SpaExcludes.Add("/health");
});
```

A file of the build wins over a route with parameters, so a module over an entity named `Asset` does not take Vite's
`assets/` folder. A literal route of the app wins over a file. Call `UseAssets()` before `UseAuthorization()`: the files
are public.

The compressed copy of a hashed text file is made once, at the smallest size, by the first request that wants it, and kept in memory: it
never changes, so the cost is not paid again. A file that may change, a file read from the build's output folder in Development, a `Range`
request and a browser that sends `br;q=0, gzip;q=0` get the file as it is. Compression of the app's own pages is separate: `AddCompression()`.
