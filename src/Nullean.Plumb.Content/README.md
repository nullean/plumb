# Nullean.Plumb.Content

A folder of Markdown files as the pages of an app that is otherwise modules: served in the app's layout, as Markdown on request, with a catalog for a menu.
Trim and NativeAOT clean (Markdig publishes without a warning).

```csharp
var docs = app.MapContent("/docs", new PhysicalFileProvider(Path.Combine(builder.Environment.ContentRootPath, "Docs")));
// docs.Pages: title, description, url of each page, for a menu in a layout
```

See [the docs](../../docs/content.md).
