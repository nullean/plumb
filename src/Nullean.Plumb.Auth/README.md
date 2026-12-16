# Nullean.Plumb.Auth

Sign-in for [Nullean.Plumb](https://github.com/nullean/plumb) apps: a cookie session, OpenID Connect and GitHub, the login
and logout routes, and the same claims whoever signed the user in.

```csharp
builder.Services.AddModules().AddJson().AddHtml().AddAuth(auth =>
{
	auth.GitHub(o =>
	{
		o.ClientId = builder.Configuration["GitHub:ClientId"]!;
		o.ClientSecret = builder.Configuration["GitHub:ClientSecret"]!;
	});
});

app.MapModules();
app.MapSignIn(); // GET /login, POST /logout
```

A provider without what it needs (a `ClientSecret`, an `Authority`, an API key or store) stops the app at start, saying which setting.

Then require it where it matters: `f.Group(g => g.RequireAuthorization())`.

## APIs

Callers that are not browsers send an API key or a JWT. A request that carries one is authenticated by it, and any other
is the cookie's, so the same `RequireAuthorization`, policies and `Authorize` guard both.

```csharp
auth.ApiKey(o => o.Keys.Add(new ApiKey(builder.Configuration["Keys:Billing"]!, "billing") { Roles = ["writer"] }));
auth.Authentication.AddJwtBearer("Bearer", o => { o.Authority = "..."; o.MapInboundClaims = false; });

builder.Services.AddAuthorization(o => o.AddRolePolicy("admins", "admin"));
```

`X-Api-Key` is the header unless `o.Header` says otherwise. Keys are compared in constant time and never logged; keys held
elsewhere go behind an `IApiKeyStore`. A missing or wrong key or token is answered `401` with `ProblemDetails`.
`AddRolePolicy`, `AddClaimPolicy` and `RequireScope` read the claims either way. See
[the docs](https://github.com/nullean/plumb/blob/main/docs/auth.md) for the whole page.

