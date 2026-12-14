---
navigation_title: Nullean.Plumb
---

# Nullean.Plumb

Vertical slices for ASP.NET Core without the plumbing. A `.Domain` project holds records and their
[Nullean.Entities](https://entities.nullean.net) rules, a `.Services` project holds plain services, and the web project says
which method does what. {{product}} supplies routes, content negotiation, validation, problem details, forms and pages.
It is trim and NativeAOT safe.

A new app, from a template:

```sh
dotnet new install Nullean.Plumb.Templates
dotnet new plumb -n Acme.Notes    # domain, services and a web host; needs the .NET 11 SDK
dotnet run --project Acme.Notes/Acme.Notes.Web
```

- [One file](single-file.md): a whole app you can run with `dotnet run`
- [Modules](modules.md): routes, operations, actions, validation
- [HTML](html.md): default pages, your own pages, forms
- [Frontend assets](assets.md): a Vite or other frontend build inside the assembly
- [Signing in](auth.md): OpenID Connect and GitHub, claims, sign-out
