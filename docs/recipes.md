# Recipes: what ASP.NET Core already provides

Plumb adds no layer over these. They are the framework's own features, applied to what Plumb maps. Each one is a few lines; where Plumb has its own page, this links to it.

## Rate limiting

```csharp
builder.Services.AddRateLimiter(o => o.AddFixedWindowLimiter("api", w => { w.PermitLimit = 100; w.Window = TimeSpan.FromMinutes(1); }));
app.UseRateLimiter();
app.MapModules().RequireRateLimiting("api");        // every module; AddModules().Group<NotesModule>(...) for one
```

## CORS

```csharp
builder.Services.AddCors(o => o.AddPolicy("spa", p => p.WithOrigins("https://app.example.com").AllowAnyHeader().AllowAnyMethod()));
app.UseCors();
app.MapModules().RequireCors("spa");
```

An MCP endpoint has its own `Origin` check (`AllowedOrigins`, see [modules](modules.md)): CORS is not what protects it.

## Forwarded headers behind a proxy

```csharp
builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
app.UseForwardedHeaders();   // first, before anything reads the scheme or the client address
```

Without it every visitor has the proxy's address (rate limits, mail limits, API key logs) and a request that came over HTTPS looks like HTTP, which leaves out HSTS and `Secure` cookies. Setting `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` does the same for the usual proxies. Trust only your own proxy: set `KnownProxies` or `KnownNetworks`.

## HSTS, security headers, compression

Plumb sends the security headers itself, HSTS included: [security](security.md). Compression is `AddCompression()`: [modules](modules.md#compression).

## Health checks, liveness and readiness

```csharp
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddCheck("db", new DbCheck(), tags: ["ready"]);           // an IHealthCheck of yours
app.MapHealthChecks("/healthz/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
app.MapHealthChecks("/healthz/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
```

Liveness says the process runs and must not depend on anything else, or a database outage restarts every instance. Readiness says it can take traffic.

## Output cache and HybridCache

A module's `Show` and `List` can be kept on the server by Plumb's output cache, which a write evicts: [modules](modules.md#keeping-answers-on-the-server). For a value you compute in a service, `builder.Services.AddHybridCache()` and inject `HybridCache`; its `GetOrCreateAsync` gives a stampede-safe, in-process cache with an optional second level. Under NativeAOT give it a serializer for your types; I have not published one with it.

## API versions

Plumb has no versions of its own. `Asp.Versioning` works on the route group the module is mapped to; keep the version in the path (`/v2/notes`) with a second module, or in a header with that library.

## Request localization

```csharp
app.UseRequestLocalization("en", "nl");   // the first is the default; reads Accept-Language
```

Plumb's page text goes through a lookup you provide, so nothing is read by reflection: [html](html.md).

## Background work, outbox and webhooks out

A job that runs on a schedule or on demand is `Module<TService>` with the built-in engine: [jobs](jobs.md). Mail has an outbox that returns at once: [auth](auth.md#sending-mail). Webhooks *in*, with their signature check, are in [security](security.md#receiving-webhooks). For webhooks *out* and domain events, subscribe to a module's change feed (`ChangeFeeds.For<T>()`, [modules](modules.md#hearing-about-changes)) and send from there; put a message bus behind it for more than one instance, because the feed is per process.

## Several tenants

By host, header, claim or the first segment of the path: [security](security.md#tenants).
