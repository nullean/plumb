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
