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

## Other providers and APIs

`auth.Authentication` is ASP.NET's own builder. A handler with a display name shows on the sign-in page:

```csharp
auth.Authentication.AddGoogle(o => { /* … */ });
```

For callers with a bearer token, add `AddJwtBearer` there and name the scheme in the policy of the routes they use.
