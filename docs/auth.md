---
navigation_title: Signing in
---

# Signing in

`dotnet add package Nullean.Plumb.Auth`

A cookie session, sign-in through OpenID Connect or GitHub, and the login and logout routes. NativeAOT safe.

```csharp
builder.Services.AddModules().AddJson().AddHtml().AddAuth(auth =>
{
	auth.OpenIdConnect("entra", "Microsoft", o =>
	{
		o.Authority = "https://login.microsoftonline.com/{tenant}/v2.0";
		o.ClientId = builder.Configuration["Entra:ClientId"];
		o.ClientSecret = builder.Configuration["Entra:ClientSecret"];
	});
	auth.GitHub(o =>
	{
		o.ClientId = builder.Configuration["GitHub:ClientId"]!;
		o.ClientSecret = builder.Configuration["GitHub:ClientSecret"]!;
	});
});

var app = builder.Build();
app.MapModules();
app.MapSignIn();
```

| Route | |
| --- | --- |
| `GET /login?returnUrl=` | goes to the provider, or asks which when there are several |
| `POST /logout?returnUrl=` | ends the session; needs the antiforgery token |

`returnUrl` has to be a path of this app. At the provider, register `/signin-{scheme}` (`/signin-entra`,
`/signin-github`) as the redirect URI.

A provider that is not set up stops the app at start, with the setting and where to give it, rather than failing a request:
`ClientId` and `ClientSecret` for GitHub; `Authority` (or `MetadataAddress`) and `ClientId` for OpenID Connect; for API
keys, a header, no empty key or name, and at least one key or a registered `IApiKeyStore`. Read a missing configuration
value as nothing: `o.ClientSecret = builder.Configuration["GitHub:ClientSecret"]!` stops the app when the secret is not
set.

Nothing requires sign-in until you say so: see [Signing in](modules.md#signing-in) for requiring it, and for how JSON
and htmx clients are answered.

## Sign-out button

In a layout:

```html
@using Nullean.Plumb.Auth

@if (HttpContext?.User.Identity is { IsAuthenticated: true } user)
{
	<span>@user.Name</span>
	@HttpContext.SignOutButton()
}
```

It ends this app's session, not the one at the provider. To end that too, call
`HttpContext.SignOutAsync("entra")` from a handler of your own.

## Hardening the session cookie

```csharp
.AddAuth(auth =>
{
    auth.OpenIdConnect(...);
    auth.HostCookie();               // __Host-plumb: Secure, HttpOnly, SameSite=Lax, Path=/, no Domain
    auth.ClearSiteDataOnSignOut();   // Clear-Site-Data: "cache", "cookies", "storage" when the user signs out
})
```

`HostCookie()` is what makes a browser refuse to let a sibling subdomain or a plain-HTTP page set or replace the session
cookie. It needs HTTPS (a browser takes `localhost` as secure) and an app that is not under a `PathBase`, so it is not the
default. `ClearSiteDataOnSignOut()` takes the directives to ask for; name fewer (`"cache"`) to keep local storage. A browser
honours the header over HTTPS only.

## Claims

Whoever signed the user in, the claims are called the same (`SignInClaims`):

| Claim | |
| --- | --- |
| `name` | `User.Identity.Name`. Falls back to the login, email or subject |
| `role` | `RequireRole` and `User.IsInRole`. A provider's `roles` are copied here |
| `sub` | the provider's id for the user |
| `email` | when the provider gives one; GitHub only for a public address |

`sub` is unique per provider only, so with several providers key your users on more than it.

Add or look up claims as a user signs in. They are stored in the cookie, so later requests do not ask again:

```csharp
auth.Claims(async (identity, context) =>
{
	var users = context.RequestServices.GetRequiredService<UserService>();
	foreach (var role in await users.RolesOf(identity.FindFirst(SignInClaims.Subject)!.Value))
		identity.AddClaim(new Claim(SignInClaims.Role, role));
});
```

## Other providers

`auth.Authentication` is ASP.NET's own builder. A handler with a display name shows on the sign-in page:

```csharp
auth.Authentication.AddGoogle(o => { /* … */ });
```

## Calling the API without a browser

A script or another service has no cookie. It sends a key or a token, and the same `RequireAuthorization`, policies and
`Authorize` that guard the routes for the browser guard them for it. A request that carries a key or a bearer token is
authenticated by that scheme. Any other request is the cookie's, so a browser is redirected to sign in as before.

### API keys

```csharp
builder.Services.AddModules().AddJson().AddAuth(auth =>
{
	auth.ApiKey(o =>
	{
		o.Header = "X-Api-Key"; // the default
		o.Keys.Add(new ApiKey(builder.Configuration["Keys:Billing"]!, "billing-service") { Roles = ["writer"] });
	});
});
```

```bash
curl -H "X-Api-Key: $KEY" https://example.com/notes
```

A key that matches gives the request a user: `Name` and `sub` are the key's name, `Roles` become `role` claims, and
`Claims` adds any other (a scope, a tenant). Every listed key is compared in constant time, so the response time does
not tell how close a guess was. No key is logged, and none is stored in the cookie or the response.

Keys that live in a database or a vault go behind `IApiKeyStore`. Register it as a service. It is asked for any key the
options do not list. Look keys up by a hash, or compare with `ApiKeys.Matches(presented, expected)`, which is also
constant time:

```csharp
sealed class KeyStore(KeyDb db) : IApiKeyStore
{
	public async ValueTask<ApiKeyOwner?> Find(string key, CancellationToken cancellationToken) =>
		await db.ByHash(Sha256(key), cancellationToken) is { } row ? new ApiKeyOwner(row.Owner) { Roles = row.Roles } : null;
}

builder.Services.AddSingleton<IApiKeyStore, KeyStore>();
```

Keep the keys in configuration or a secret store, never in source, and store only a hash of each when you can.
A missing or wrong key is answered `401` with a `ProblemDetails` body and a `WWW-Authenticate: ApiKey header="X-Api-Key"`
challenge. A key whose owner a policy refuses is answered `403` the same way.

### Keys that users make for themselves

```csharp
builder.Services.AddManagedApiKeys<EfApiKeyRecords>();            // your IApiKeyRecords, over your database
builder.Services.AddModules().AddJson().AddAuth(auth => auth.ApiKey());
```

```csharp
[Module("/keys")]
public sealed class KeysModule : Module<ApiKeyInfo, string, ApiKeyManager>
{
	protected override void Configure(ModuleBuilder<ApiKeyInfo, string, ApiKeyManager> f)
	{
		f.List.UseAsync((keys, request, cancellation) => keys.List(request.User.Identity!.Name!, cancellation));
		f.Create.UseAsync((keys, key, request, cancellation) => keys.Create(request.User.Identity!.Name!, key.Name, key.Scopes, key.Expires, cancellation));
		f.Delete.UseAsync((keys, id, request, cancellation) => keys.Revoke(request.User.Identity!.Name!, id, cancellation));
	}
}
```

A user posts `{"name":"ci","scopes":["notes:write"],"expires":"2027-01-01T00:00:00Z"}` and the answer has the secret, `plk_...`, **once**: only a SHA-256
hash is kept (a secret is 256 random bits, which is why a fast hash is right), so nobody, the app included, can show it again. `GET /keys` lists
only the caller's own keys with their last use, expiry and whether they were revoked, and `DELETE /keys/{id}` revokes one of theirs (another
user's id is a 404). Put the module behind a sign-in that is not an API key, so a key cannot make keys.

A request with such a key is signed in as its owner, with a `scope` claim for each scope the key was given, so `RequireScope("notes:write")` limits
it to what it was made for. A revoked or expired key is `401`. `lastUsed` is stamped at most once a minute for a key, so a busy client does not write
on every request. `IApiKeyRecords` is the app's table (add, find by hash, list for an owner, revoke, touch); `InMemoryApiKeyRecords` is one for tests
and development. Keys listed in options and keys of an `IApiKeyStore` of your own keep working next to these.

### JWT bearer

The handler is ASP.NET's. `dotnet add package Microsoft.AspNetCore.Authentication.JwtBearer`, add it under the name
`Bearer`, and map the claims the way the rest of this package reads them:

```csharp
auth.Authentication.AddJwtBearer("Bearer", o =>
{
	o.Authority = "https://login.microsoftonline.com/{tenant}/v2.0";
	o.Audience = "api://notes";
	o.MapInboundClaims = false;                                  // keep `sub`, `role` and `scope` as the token names them
	o.TokenValidationParameters.NameClaimType = SignInClaims.Name;
	o.TokenValidationParameters.RoleClaimType = SignInClaims.Role;
});
```

A request with `Authorization: Bearer <token>` is then validated by that handler. The scheme must be called `Bearer`,
the name `AddJwtBearer` uses by default. A missing or invalid token is answered `401` with the same `ProblemDetails`
body as the other schemes, on a module's routes. A route you map yourself gets what ASP.NET answers: an empty `401`.

### Roles, claims and scopes

Policies read the claims, whoever authenticated the caller:

```csharp
builder.Services.AddAuthorization(o =>
{
	o.AddRolePolicy("admins", "admin");                 // `role` is admin
	o.AddClaimPolicy("acme", "tenant", "acme");         // the claim `tenant` is acme; no value means any
	o.AddPolicy("writers", p => p.RequireAuthenticatedUser().RequireScope("notes:write"));
});

f.Group(g => g.RequireAuthorization());                // any signed-in user, key or token
f.Delete.Use(...).Endpoint(e => e.RequireAuthorization("admins"));
f.Update.Endpoint(e => e.RequireAuthorization("writers"));
```

`RequireScope` needs every scope it names. It reads `scope` (a space separated list, as OAuth servers send it) and
`scp`. Give a key a scope with `Claims = [new Claim("scope", "notes:read notes:write")]`.

For an endpoint that only a key or token may reach, name the scheme in the policy
(`p.AddAuthenticationSchemes(ApiKeyDefaults.Scheme)`): the cookie then has no say, and a missing key is answered `401`
rather than redirected.

Passkeys and two-factor sign-in are not part of this package. ASP.NET Core Identity covers them.

> The sign-in cookie, antiforgery tokens and account links are protected with keys that are lost on a restart unless you say where to keep them: see [Data Protection keys](security.md#data-protection-keys).

## Sending mail

Confirmations, resets and invitations need mail. `AddMail` gives the app an outbox that returns at once and a background service that sends:

```csharp
builder.Services.AddModules().AddJson().AddMail(o =>
{
	o.From = "app@example.com";
	o.Smtp("smtp.example.com", 587, user, password);   // STARTTLS; o.Memory() in development
});

// anywhere a service takes IMailOutbox:
mail.Send(new Mail("ada@example.com", "Confirm your address", "Follow this link: ...", "<p>Follow <a href=\"...\">this link</a>.</p>"));
```

- **A request never waits for a mail server.** `Send` queues; a failed send is tried again after each of `o.RetryDelays` (5 s, 30 s, 5 min), then given up on:
  logged with its subject (never the address, which is a person's) and kept in `IMailOutbox.Failed` for a page or a metric. What is queued when the app stops is lost unless
  the outbox keeps a spool (next point), or you use your own `IMailSender` over a durable queue.
- **`o.Spool("/var/lib/app/mail")` keeps each mail as a file from the moment it is asked for until it has gone**, so a restart, a crash or a deploy loses nothing: what is
  left is sent when the app starts. A file is written whole and renamed, so a crash leaves a complete one or none. A mail given up on moves to `failed/` there (and one
  that cannot be read, to `failed/` with `.unreadable`) instead of being tried at every start. It is *at least once*: a mail that went just before a crash is sent again.
  If the file cannot be written, `Send` throws, so the request fails rather than losing the mail quietly. The directory holds personal data (addresses and links): give it
  the permissions of any other secret, and one directory to one instance; several instances need a queue of their own, behind an `IMailSender`.
- **It needs a transport, or the app does not start**: `o.Smtp(...)` (with `o.From`), `o.Memory()` for development and tests, or your own `IMailSender` (an API
  such as a provider's HTTP endpoint) registered in the services. Mail is never silently dropped.
- **`Mail` refuses what makes a header say more than it should**: an address that is not one plain address (no display name, no line break) and a subject
  with a line break.
- **Tests**: `AddMail(o => { o.Memory(); o.Run = false; })`, then `host.DeliverMailAsync()` and `host.Mail.Sent` in `Nullean.Plumb.Testing`. The SMTP path is tested against an in-process
  server, so what goes over the wire is read, not assumed.

### Mail written as a Razor slice

With `Nullean.Plumb.Html`, a mail body is a slice like a page (`Mails/Confirm.cshtml`, a `@model` of your own), and `ComposeAsync` makes the `Mail`:

```csharp
var mail = await Confirm.Create(new ConfirmModel(name, link)).ComposeAsync("ada@example.com", "Confirm your address");
outbox.Send(mail);
// a text of your own: ....ComposeAsync(to, subject, text: ConfirmText.Create(model))
```

The slice encodes what it writes, as pages do. Without a text slice the text is taken from the HTML: `<style>`, `<script>` and the head are dropped, a link is `words (address)` (or the address alone when the words are it),
paragraphs and headings are separated by a blank line and list items and rows by a line break, and entities are decoded. That is a good plain text for simple mails; write a text slice when it is not. Mail sent from a job has no request,
so its slice must not use `HttpContext`; pass `context:` when it does. The slice is rendered when you call `ComposeAsync`, in the request: the outbox then holds a finished `Mail`, which is what a spool keeps.

Not done: a spool shared by several instances. Images are linked, not attached.

## Accounts of your own

When the app has its own users, not a provider's:

```csharp
builder.Services.AddModules().AddJson().AddHtml()
	.AddMail(o => o.Smtp("smtp.example.com", 587, user, password))   // the links go by mail
	.AddAuth(auth => auth.LocalAccounts(o => o.BaseUrl = "https://example.com"));

builder.Services.AddSingleton<IAccountStore, MyAccountStore>();       // over your database; o.InMemory() for development
app.MapSignIn();
```

`MapSignIn()` then also maps `/register`, `/confirm`, `/forgot`, `/reset`, `POST /password` (change it, signed in) and puts a password form on `/login`, next to any
provider. Pages are in the app's layout, forms carry the antiforgery token, and every `returnUrl` stays a path of the app.

What it decides for you:

- **Passwords** are PBKDF2-HMAC-SHA256 with 600,000 rounds and a salt of their own, written as `v1.rounds.salt.hash`, compared in constant time, and made again
  on the next sign-in when the rounds were fewer. A password is 10 to 128 characters and not the address (`MinPasswordLength`, `MaxPasswordLength`); length is what
  makes one strong, so no mix of characters is asked for.
- **An address is confirmed** by a link in mail before it can sign in. Links are data-protection tokens with a lifetime (2 days to confirm, 1 hour to reset) and carry the
  account's security stamp, so using one, or changing the password, ends every link sent before it. Following a reset link confirms the address too.
- **Nothing says which addresses have accounts.** Registering, asking for a reset, and a wrong password give the same answer and the same cost whether the account exists,
  is locked or is unconfirmed (an unknown address is hashed against a decoy). Nothing is mailed to an address that is taken.
- **Lockout**: 5 wrong passwords in a row lock the account for 15 minutes (`MaxFailedAttempts`, `LockoutFor`); a right one clears the count.
- **Requests are limited by address**: 20 posts to these routes from one address in a minute, then a `429` with `Retry-After` (`MaxRequestsPerAddress`, `RateWindow`; 0 turns
  it off). That is what stops one password being tried on many accounts, which a lockout of each account does not see. The address is the connection's, so behind a proxy
  call `UseForwardedHeaders` or every visitor shares the proxy's. A mailbox is sent at most 3 reset links an hour (`MaxResetMailsPerHour`), and the page says the same either way.
  Counts are kept in memory by each instance: with several, the limits are each one's. `/password` is limited once the visitor is signed in, since anonymous requests do not reach it.
- **A new password ends the old sessions.** The session cookie carries the stamp and every request checks it against the store, so someone who had the old password is
  signed out when it is reset or changed (one store lookup a request; cache it in your `IAccountStore` if that matters).
- **`BaseUrl` is required** and is what links start with: a request's `Host` is whatever the sender wrote, so building links from it lets anyone have a reset link
  for your user pointed at their own site. The app does not start without it, without `AddMail`, or without a store.

What it does not do, and the app must: limit requests across instances, keep the data-protection
keys where every instance can read them (the links are protected with them), second factors (TOTP, passkeys), and roles: add them with `auth.Claims(...)` from your own
data. A custom `IAccountStore` must make `CreateAsync` atomic, so two sign-ups with one address cannot both win.
