---
navigation_title: Nullean.Plumb
---

# Nullean.Plumb

Vertical slices for ASP.NET Core without the plumbing. A `.Domain` project holds records and their
[Nullean.Entities](https://entities.nullean.net) rules, a `.Services` project holds plain services, and the web project says
which method does what. {{product}} supplies routes, content negotiation, validation, problem details, forms and pages.
It is trim and NativeAOT safe.

New here? [Getting started](getting-started.md) makes an app from a template in three commands.

- [Getting started](getting-started.md): a template, one file, or a package in an app you have
- [One file](single-file.md): a whole app you can run with `dotnet run`
- [Modules](modules.md): routes, operations, actions, validation
- [HTML](html.md): default pages, your own pages, forms
- [Frontend assets](assets.md): a Vite or other frontend build inside the assembly
- [Signing in](auth.md): OpenID Connect and GitHub, claims, sign-out, API keys and JWT bearer for API callers
- [Testing](testing.md): start the app or a module in memory, and assert on problem details and `422` forms
