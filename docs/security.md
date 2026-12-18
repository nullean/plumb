# Security headers

`AddModules()` sends the headers every production site is expected to send, on every response: a module's, a `404`, a static
file. There is nothing to call. `AddSecurityHeaders(configure)` changes them and `WithoutSecurityHeaders()` sends none, for an
app whose proxy or gateway owns them.

| Header | Default | Change it |
|---|---|---|
| `X-Content-Type-Options` | `nosniff` | `Nosniff = false` |
| `Referrer-Policy` | `strict-origin-when-cross-origin` | `ReferrerPolicy = "no-referrer"`, or `null` |
| `Content-Security-Policy` | `frame-ancestors 'self'` | `FrameAncestors = "https://embed.example"`, or `null` |
| `Strict-Transport-Security` | `max-age=31536000`, over HTTPS and outside Development | `Hsts = TimeSpan.FromDays(30)`, or `null`; `HstsIncludeSubDomains`, `HstsPreload` |

```csharp
.AddSecurityHeaders(h =>
{
    h.FrameAncestors = null;                          // your own Content-Security-Policy says it
    h.Header("Permissions-Policy", "camera=(), microphone=()");
});
```

- A header the response already has is kept (so a proxy's or an endpoint's own wins): an endpoint, or your own middleware, that sets `Content-Security-Policy` wins
  over the default. Headers are not merged, so an app that writes a full policy sets `FrameAncestors = null` and puts
  `frame-ancestors` in its own.
- HSTS is left out in Development and on a request that did not arrive over HTTPS (behind a proxy that ends TLS, use
  `UseForwardedHeaders`), since a browser remembers it per host, `localhost` included. `includeSubDomains` and `preload`
  are off: both commit more than this app.
- `frame-ancestors 'self'` stops other sites framing the app. An app that is meant to be embedded sets `FrameAncestors` to the sites that may.
- The default styles need no inline style or script, so a strict policy does not break them.

## Receiving webhooks

A provider signs what it sends with a shared secret, and the check has a known shape: read the raw body once under a size limit,
compute an HMAC-SHA256, compare it in constant time, and for a scheme with a timestamp refuse one that is too old.

```csharp
var github = WebhookVerifier.GitHub(config["Hooks:GitHub"]!);                                    // X-Hub-Signature-256: sha256=…
var stripe = WebhookVerifier.Stripe(config["Hooks:Stripe"]!, tolerance: TimeSpan.FromMinutes(5)); // Stripe-Signature: t=…,v1=…

f.Routes(app =>
{
    app.MapPost("/hooks/github", (PushEvent push) => Handle(push)).RequireWebhook(github);   // the handler only runs for a signed body

    app.MapPost("/hooks/stripe", async (HttpContext context) =>
    {
        if (await context.ReadWebhookAsync(stripe) is not { } body)
            return Results.Empty;                                                           // the 401 or 413 is already written
        return Handle(body.Span);
    });
});
```

- A signature that is missing, malformed, wrong or too old is the same `401` problem, so it does not say which part was wrong.
  A body over `MaxBytes` (1 MB unless said otherwise) is a `413`, also when it does not say how long it is.
- The body is buffered, so a filter-protected handler can still bind it (`PushEvent` above) or read it again.
- `AlsoAccept(secret)` takes a second secret, so one can be replaced without a window in which deliveries fail.
- The window uses the registered `TimeProvider`. Beyond it, a replay of a request inside the window is yours to catch: key on the
  event's id, for instance with the same store `Idempotency-Key` uses.
- A filter runs on a route you map as a minimal API (`f.Routes`, an `IModule`), not on the routes Plumb maps for a module.

## Server-Timing

In Development every answer carries `Server-Timing: app;dur=12.3`, the milliseconds the app took to start answering, which the
browser's network panel shows under Timing. Elsewhere it is left out, since it tells whoever can read it how busy the server is;
`AddModules().AddServerTiming()` sends it in every environment. A `Server-Timing` header your own code set stays, and this metric
is added after it.

## Hearing about a blocked resource

A Content Security Policy that blocks something says so, if it is told where. `MapCspReports()` is that place:

```csharp
app.MapCspReports();   // POST /_plumb/csp
```

```
Content-Security-Policy: default-src 'self'; report-uri /_plumb/csp
```

or with the Reporting API, `Reporting-Endpoints: csp="/_plumb/csp"` and `report-to csp` in the policy. It reads both bodies
(`application/csp-report` and `application/reports+json`), logs each violation as a warning with the directive and the blocked address
(shortened) and counts it in `plumb.csp.violations`, tagged with the directive, so an alert can say "script-src went from 0 to 40".
Anyone can post to it, so a directive that is not a short lowercase name is counted as `other`, and a body that is not a report is a 400.

## security.txt and change-password

```csharp
app.MapSecurityTxt(o =>
{
    o.Contact("mailto:security@example.com").Policy("https://example.com/security");
    o.Expires = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
    o.PreferredLanguages = "en, nl";
});
app.MapChangePassword("/account/password");
```

`MapSecurityTxt` serves `/.well-known/security.txt` (RFC 9116, `text/plain`). It throws when the app starts if the file would be
invalid: no `Contact`, an `Expires` that is missing or already past (a file that has run out is worse than none, so renew it with the
release), a contact that is not an `https:`, `mailto:` or `tel:` address, or a value with a line break in it. `MapChangePassword`
redirects `/.well-known/change-password` to a path of your app, the address password managers ask for; anything that is not a path of
the app is refused when it is mapped.

## Real-user Web Vitals

```csharp
app.MapWebVitals();   // POST /_plumb/vitals, GET /_plumb/vitals.js
```

```html
<script src="/_plumb/vitals.js" data-endpoint="/_plumb/vitals" defer></script>
```

The script measures LCP, CLS, INP and TTFB in the browser and sends them with `sendBeacon` as the page is left. Each value is added to the
`plumb.web.vital` histogram, tagged with the metric, so real-user numbers appear next to the operation metrics in whatever collects the meter,
with no third party. Anyone can post to the address, so it keeps nothing but the number: a name other than LCP, CLS, INP, FCP or TTFB, or
a value that is not a number from 0 to 1,000,000, is a 400. It is opt-in, since the script is only worth sending to pages you want measured.

## Personal data: export and erase

```csharp
// in each module that holds rows somebody owns
f.PersonalData((notes, request) => notes.OwnedBy(request.User.Identity!.Name!));                     // erased through Delete
f.PersonalData((bills, request) => bills.OwnedBy(request.User.Identity!.Name!), b => b with { Payer = "erased" }); // kept, anonymised

app.MapPersonalData();   // GET /me/data, DELETE /me
```

`GET /me/data` answers everything the signed-in user owns in all the modules that declared it, as one JSON download with a property for each
module. `DELETE /me` erases it and answers what was done: `{"NotesModule":{"deleted":2,"anonymised":0,"failed":[]}, ...}`. Both need a signed-in user,
are never cached, and erasing twice finds nothing the second time.

Plumb does not guess what is personal or who owns a row: **you say which rows** (the delegate), and what to do with each (delete, or anonymise
with the value you return). Erasing goes through the module's own `Delete` or `Update`, so its service, the entity's rules for the anonymised value,
the output cache and the change feed all run; a row whose call says no, or whose anonymised value breaks a rule, stays and is named in `failed`,
so the report can say plainly what was not erased. The policies and `When` of those operations are not asked: it is the user's own data, and a
rule that stops a delete in the app's screens is not a reason to keep a person's data. The account itself, files outside modules, backups and
logs are yours to deal with; whether a row may be kept for a legal duty (an invoice) is for you to decide, not for a library. This is a
mechanism, not legal advice.

## Data Protection keys

Several things Plumb does are signed or encrypted with ASP.NET Core Data Protection: the **antiforgery token** in every form, the **flash notices** that survive a redirect, the **sign-in cookie** (`AddCookie`), and the one-use links of
**local accounts** (email confirmation and password reset). All of them are only as lasting as the key ring. If the keys are lost, or two instances do not share them, a form someone has open is refused (`400`), a notice is not
shown, a signed-in user is signed out and a link in an email stops working.

Where the keys go by default is ASP.NET Core's choice (see its [key management](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/default-settings) page): Azure App Service keeps them in
`%HOME%\ASP.NET\DataProtection-Keys`, an app with a user profile in `%LOCALAPPDATA%\ASP.NET\DataProtection-Keys` (`~/.aspnet/DataProtection-Keys` elsewhere), IIS in the registry, and **otherwise they are kept in memory and lost when the
process stops**. A container that runs as a non-root user with no home folder is that last case, and so is a second copy of the app behind a load balancer: each makes its own keys. A restart or a deploy then signs everyone out.
The startup log says so: look for `Using an in-memory repository`. I have not run the template's image to see which case it falls into; check its log.

Say where the keys go, once, before `AddModules()`:

```csharp
// a folder that outlives the container: a mounted volume
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo("/data/keys")).SetApplicationName("acme-notes");

// several instances: one store they all read
builder.Services.AddDataProtection().PersistKeysToDbContext<AppDb>();                 // Microsoft.AspNetCore.DataProtection.EntityFrameworkCore
builder.Services.AddDataProtection().PersistKeysToStackExchangeRedis(redis, "dpkeys"); // Microsoft.AspNetCore.DataProtection.StackExchangeRedis
builder.Services.AddDataProtection().PersistKeysToAzureBlobStorage(blobUri);          // Azure.Extensions.AspNetCore.DataProtection.Blobs
```

`SetApplicationName` has to be the same on every instance that should read each other's data. Pointing the keys at a store switches off ASP.NET Core's encryption of them at rest, so protect the folder or the table
(`ProtectKeysWithCertificate`, or the store's own encryption). Keep old keys: deleting one makes what it protected unreadable. Keys last 90 days and are renewed on their own.

In a Docker run of the template, mount a volume and persist to it: `docker run -v acme-keys:/data/keys ...`, with the folder writable by the image's user.

## Tenants

An app for several customers says whose each request is, once:

```csharp
builder.Services.AddModules().AddJson().WithTenants(TenantFrom.Subdomain("example.com"));   // acme.example.com is "acme"
```

`TenantFrom` has `Subdomain(baseDomain)`, `Claim("tid")` (whose account the user signed in to, which a client cannot pick) and `Header(name)` (only behind a
proxy that sets or strips it: a header any client may send is a tenant any client may pick); any `Func<HttpContext, string?>` works. Then:

- A request of a module that is nobody's (no such subdomain, no claim, a blank header) is a `404` with problem details, and calls nothing.
- Every call gets it as `request.Tenant`: `f.List.Use((s, request) => s.All(request.Tenant))`.
- What belongs to another tenant is answered with `null`, which is a `404` and not a `403`, so that its existence is not given away. Keeping the data apart is the
  service's job, done with that one value; Plumb reads no data.
- An `Idempotency-Key` is one tenant's: the same key sent by two tenants is two requests. The output cache varies by tenant, so an answer made for one is never
  served to another (the cache is for anonymous requests; a tenant picked by header or path is not in its key by default, and is put there).

### Tenants in the path

`/acme/widgets` for tenant `acme`: put the tenant in the path with `TenantFrom.PathPrefix()` and `UseTenantPath()`:

```csharp
builder.Services.AddModules().AddJson().AddHtml().WithTenants(TenantFrom.PathPrefix());
// ...
app.UseTenantPath(tenant => tenants.Contains(tenant));   // optional: which first segments are tenants
app.UseRouting();                                        // after it: routing has to see the path without the tenant
app.MapModules();
```

The first segment is moved into the **path base**, so the module's routes are its own (`/widgets`) and everything Plumb writes (a `Location`, a link, a form's `action`, a feed) keeps
the tenant in front, as it keeps an app's own path base. By default any label (lower case letters, digits and dashes) is a tenant, and a segment that starts with `_` or `.` (`/_plumb/…`)
never is; give `UseTenantPath` a function when the app has pages of its own, such as `/docs`, which are nobody's and stay in the path. A request with no tenant is the same `404`, and
the tenant is the same `request.Tenant`, idempotency key scope and cache key as for a host or a header. Call it after `UsePathBase` if there is one, and before `UseRouting()`.
A path is the client's to choose, so as with a header, check in the service that the signed-in user may use the tenant it names (a `Claim("tenant")` policy or a `Claim` resolver).

### Change feeds by tenant

A `Change<T>` carries `Tenant`, the tenant of the request that made it (null in an app without tenants). `f.Events.Changes()` streams a request's own tenant's changes and nobody else's, with nothing to
write; a consumer that lives as long as the host takes one tenant with `feed.Watch("acme", token)`, or all of them with `feed.Watch(token)` and reads `change.Tenant`.

A generated client carries the tenant in its `HttpClient`: [a client for another app](modules.md#a-client-for-another-app). A typed route (URL helper) that adds the tenant is not built: the request's path base already carries it.
