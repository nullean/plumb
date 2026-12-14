# Forwarding

`dotnet add package Nullean.Plumb.Proxy`

Passes requests on to another HTTP service, streaming both ways, on YARP's forwarder. NativeAOT safe.

```csharp
builder.Services.AddForwarding();

// anywhere in the app
app.MapForward("/search/{**rest}", "https://search.internal/api");

// or a route of a module, under its prefix and conventions
f.Forward("/{id}/files/{**rest}", services => services.GetRequiredService<FileService>().Url + "/notes/{id}");
```

A forwarded route of a module gets the module's `Group` conventions, such as `RequireAuthorization`; `endpoint:` adds
some to that route alone.

`{name}` in the destination takes the route value of that name; what `{**rest}` matched is appended, with the query
string. A path with `.` or `..` segments is refused.

By default the app's `Cookie` and `Authorization` headers stay behind and the other service cannot set cookies
(`options.Cookies`, `options.Authorization`). `options.Request` has the last word, for instance to add an API key.

A `POST` with a form's content type needs the antiforgery token in the `RequestVerificationToken` header when the app
uses antiforgery: the body is passed on unread, so a token inside it is not looked for.
