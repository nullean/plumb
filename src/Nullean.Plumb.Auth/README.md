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

Then require it where it matters: `f.Group(g => g.RequireAuthorization())`.
