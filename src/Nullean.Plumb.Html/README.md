# Nullean.Plumb.Html

HTML for [Nullean.Plumb](https://www.nuget.org/packages/Nullean.Plumb) modules with
[RazorSlices](https://github.com/DamianEdwards/RazorSlices): default list, show and form pages, typed form helpers,
antiforgery and htmx fragments. Trim and NativeAOT safe.

```csharp
builder.Services.AddModules().AddJson().AddHtml();   // JSON too, on the same routes, picked by Accept
app.MapModules();
```

The HTML host also maps `GET /notes/new`, `GET /notes/{id}/edit`, `POST /notes/{id}` and `POST /notes/{id}/delete`.

## Your own pages

A host with `.cshtml` of its own also needs `dotnet add package RazorSlices`.

Add `ListPage.cshtml`, `ShowPage.cshtml` or `FormPage.cshtml` in the folder named after the module (`NotesModule` →
`Notes/`), and `Common/Layout.cshtml` for the page around them. Each page is a fragment; the layout wraps it unless
htmx asked for a part of the page.

```cshtml
@inherits Slice<FormModel<Note>>
<main>
	@using (var f = BeginForm(Model.Form))
	{
		@f.Input(n => n.Title)
		@f.TextArea(n => n.Body)
		@f.Errors()
		@f.Submit("Save")
	}
</main>
```

```cshtml
@inherits RazorSlice<Page>
<!DOCTYPE html>
<html lang="en"><head><title>@Model.Title</title></head><body>@await RenderPartialAsync(Model.Body)</body></html>
```

`_ViewImports.cshtml` needs these two lines, or the app does not compile:

```cshtml
@removeTagHelper *, Microsoft.AspNetCore.Mvc.Razor
@removeTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
```

## Forms

A rejected post comes back as the form with a 422, each message beside its field. A successful one redirects with a 303.
Every post that is not JSON needs the antiforgery token, which `BeginForm` and `Model.Button(url, text)` write.
A field the form did not send keeps the stored value on an edit. v1 edits strings, numbers, booleans, enums, dates and
times; a property of another type is left off the form with warning `PLMB003`.
