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

While developing, browse Vite's dev server: it reloads in place and sends `/api` to the app.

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
