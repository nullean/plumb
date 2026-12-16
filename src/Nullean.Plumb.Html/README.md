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
<html lang="en"><head>@Model.Head<title>@Model.Title</title></head><body>@await RenderPartialAsync(Model.Body)</body></html>
```

`_ViewImports.cshtml` needs these two lines, or the app does not compile:

```cshtml
@removeTagHelper *, Microsoft.AspNetCore.Mvc.Razor
@removeTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
```

## Scripts and styles

`@Model.Head` carries what htmx needs and whatever is registered as `IHeadContent`.
[Nullean.Plumb.Assets](https://www.nuget.org/packages/Nullean.Plumb.Assets) registers the tags of a Vite build.

Without a `Common/Layout.cshtml` of your own, the pages link default styles served from `/_plumb/styles.<hash>.css`
with `Cache-Control: immutable`. Plumb writes no inline `<script>`, `style=""` or event attribute, so a policy of
`default-src 'self'` works. See "Content security policy" in the HTML docs.

## Validation and htmx

The annotations become `required`, `maxlength`, `pattern` and the like, so the browser checks them with no script. With
htmx 2 loaded, one call does more:

```csharp
builder.Services.AddModules().AddHtml().EnhanceWithHtmx(o => o.InfiniteScroll = true);
```

The server's rules are then asked as a form is filled in, rows are added and buttons act without a reload, and lists
search and load their next page in place. Without the script, everything posts and links as before. See
[the docs](https://github.com/nullean/plumb/blob/main/docs/html.md#htmx).

An app with no layout and no stylesheet gets a small default one; `WithoutDefaultStyles()` turns it off.

## Layouts

`Notes/Layout.cshtml` is the layout of everything `NotesModule` renders, its default, error and confirm pages included,
instead of `Common/Layout.cshtml`.

A page can bring layouts of its own instead, with RazorSlices' `IUsesLayout`, nested as deep as you like and across
assemblies. Plumb then renders the page in those and in none of its own. Plumb's two layouts can declare `IUsesLayout`
too, so the default pages sit in the same outer layout as yours.

```cshtml
@inherits RazorSlice<ShowModel<Note>>
@implements IUsesLayout<_Section, SectionModel>
@functions {
	public SectionModel LayoutModel => new(Model.Item.Title);
}
<main>@Model.Item.Body</main>
```

```cshtml
@inherits RazorLayoutSlice<ChromeModel>
<!DOCTYPE html>
<html lang="en">
<head>@this.PlumbHead()<title>@Model.Title</title>@await RenderSectionAsync("head")</head>
<body>@this.PlumbNotices()@await RenderBodyAsync()</body>
</html>
```

In the outermost layout of your own:

- `@this.PlumbNotices()` writes what a change warned about, and a form's warnings. Without it they are not shown.
- `@this.PlumbHead()` writes what `@Model.Head` does in `Common/Layout.cshtml`, registered `IHeadContent` included.

RazorSlices asks only a layout's direct child for a section, so a layout in the middle hands the page's sections up:
`protected override async Task ExecuteSectionAsync(string name) { await RenderSectionAsync(name); }`.

## Navigation

Any layout, nested or not, asks for the app's links with `@this.PlumbNav()` and for the way down to the page with
`@this.PlumbBreadcrumbs(Model.Title)`. Both are lists of `NavItem(Title, Href, Current)`; the markup and the styles are yours.

```cshtml
<nav>
	@foreach (var item in this.PlumbNav())
	{
		<a href="@item.Href" aria-current="@(item.Current ? "page" : null)">@item.Title</a>
	}
</nav>
<ol>
	@foreach (var crumb in this.PlumbBreadcrumbs(Model.Title))
	{
		<li><a href="@crumb.Href" aria-current="@(crumb.Current ? "page" : null)">@crumb.Title</a></li>
	}
</ol>
```

- The navigation has a link to the list of every module that declares `f.List`, except a module under another record
  (its pattern has parameters). A link says the entity in the plural: `Note` is "Notes", `TeamMember` is "Team members".
  The module the request is in is current: the link with the longest path the request is under.
- `[Nav("Reading list", Order = 2)]` on a module sets its title and its place: lower first, and the modules that say
  nothing are at 0 in the order of their class names. `[Nav(Hidden = true)]` leaves a module out.
- Breadcrumbs start at the first module of the chain. For `BasketLinesModule` with the pattern `/baskets/{basket}/lines`
  next to a `BasketsModule` that is "Baskets", the record (`7`, as the route has it) and "Basket lines". Pass the page's
  title to end with a link to the page itself when it is not the list. They are empty on a page no module answered.
- Every link follows where the host mapped the module, the prefix of `MapModules("/app")` and the request's `PathBase`
  included. The nav is not filtered by what the user may do: a module behind `RequireAuthorization()` is still a link.

## Error pages

A browser (its `Accept` names `text/html`) that is answered `403`, `404` or `500` with no body at all gets a page in your
layout: an address no route matches, a `Results.Forbid()`, an exception nobody handled. Anything that wrote a body, such as a
module's problem details, and every client that does not ask for HTML are answered as before.

`Common/ErrorPage.cshtml` replaces the default. Its model is an `ErrorModel` with the `Status`, a `Title` and a `Detail`.

```html
@inherits RazorSlice<ErrorModel>
<main id="main">
	<h1>@Model.Title</h1>
	<p>@Model.Detail</p>
</main>
```

An exception is logged and answered with the `500` page, which says nothing of it. In `Development` Plumb leaves the exception
to the developer exception page. An app that handles exceptions itself (`UseExceptionHandler`) keeps doing so; Plumb only
fills a `500` that came out empty. `MapSpa` answers every address it does not exclude with its own page, so only the excluded ones reach this.

## Your own models

A page of yours takes `ListModel<T>`, `ShowModel<T>` or `FormModel<T>`, and a layout takes `Page`, until a composer
builds something else. `AddHtml()` finds composers in your app and registers them as scoped. Their constructors take what
the app registers.

One page, named by the model it is composed from:

```csharp
public sealed record NoteShow(ShowModel<Note> Page, IReadOnlyList<Note> Related);

public sealed class NoteShowComposer(NoteService notes) : IViewComposer<ShowModel<Note>, NoteShow>
{
	public ValueTask<NoteShow> Compose(ShowModel<Note> model, HttpContext context) => new(new NoteShow(model, notes.All()));
}
```

Every page of yours that has no composer of its own, with a model of your own around Plumb's:

```csharp
public sealed record AppView<TModel>(TModel Page, User User);

public sealed class AppComposer<TModel>(ICurrentUser users) : IViewComposer<TModel, AppView<TModel>>
{
	public async ValueTask<AppView<TModel>> Compose(TModel model, HttpContext context) => new(model, await users.Get(context));
}
```

```cshtml
@inherits Slice<AppView<FormModel<Note>>>
<main>
	<p>Signed in as @Model.User.Name</p>
	@using (var f = BeginForm(Model.Page.Form)) { @f.Input(n => n.Title) @f.Submit("Save") }
</main>
```

`ILayoutComposer<TLayout>` builds the model of `Common/Layout.cshtml`, and `ILayoutComposer<NotesModule, TLayout>` the
model of `Notes/Layout.cshtml`. It is given the `Page`: its `Title`, `Body`, `Model` (what the page was given; null on an
error or confirm page), `Module` and `Status`. A layout composer runs for error pages too, so it cannot assume a user.
For something only some pages have, such as a description for the `<head>`, have those models implement an interface of
yours and test `page.Model is IHasDescription`.

A layout a page declares itself gets its model from the page, in `LayoutModel`, which is synchronous: load what it needs
in the page's composer.

- Composers are for `.cshtml` pages; the default pages take Plumb's models.
- A page takes one composer, not a chain of them.
- A page whose `@inherits` does not match what its composer returns does not compile.
- `PLMB010`: two composers for one model. `PLMB011`: a composer nothing calls.

## Pages from a library

A library can carry its modules' pages with them. Make it a Razor class library that references `Nullean.Plumb.Html` and
`RazorSlices`, and lay it out like an app: `ListPage.cshtml`, `ShowPage.cshtml`, `FormPage.cshtml` and `Layout.cshtml`
in the folder named after the module, with composers beside them. The app's `AddHtml()` finds them through its
reference; there is nothing to call.

- What the app has wins: its own page or module layout is used instead of the library's.
- Only the app's `Common/Layout.cshtml` is used. An outer layout that several libraries share is one a page or a
  module's layout declares with `IUsesLayout`, and it can live in a library of its own.
- A generic composer in a library is for that library's pages, and the app's for the app's.
- `PLMB012`: two libraries have the same page, and the app has none of its own.

## Forms

A rejected post comes back as the form with a 422, each message beside its field. A successful one redirects with a 303.
Every post that is not JSON needs the antiforgery token, which `BeginForm` and `Model.Button(url, text)` write. The one
exception has no body and no `Content-Type`, and either `Sec-Fetch-Site: same-origin` or neither that header nor
`Origin`: a script on the app's own page, or a client that is not a browser.
A field the form did not send keeps the stored value on an edit. Forms edit strings, numbers, booleans, enums (radios
with `[UIHint("radio")]`, checkboxes for a `[Flags]` one), dates and times, records made of those, and lists and arrays
of either, where a list of strings with `[AllowedValues]` is a group of checkboxes. Anything else is left off the form
with warning `PLMB003`, as is a record inside itself. `[Constraints]` on a nested record puts its errors beside the field, under the
same path the API reports (`Lines[0].Sku`).

## Nested records and lists

A nested record is a group of fields; a nullable one left blank is null. A list is a row per item with buttons that add
and remove rows. They post the form and show it again without saving, so they need no JavaScript. A row keeps what the
form does not show when other rows are removed, and a new row left blank is dropped. Up to 200 rows; `FormOptions`
limits how many fields a form may post.

In your own page, `f.Input(n => n.Ship.City)` writes one field further down, `f.Input(n => n.Lines)` a whole list, and
`f.Rows` lets you lay a row out yourself:

```cshtml
@foreach (var row in f.Rows(o => o.Lines))
{
	@row.Input(l => l.Sku)
	@row.Input(l => l.Count)
	@row.Remove()
}
@f.AddRow(o => o.Lines)
```

## Lists of different types

A list of a base record whose types `[JsonDerivedType]` names, or of a union, is a row per item with a choice of type,
the fields of that type, and a button to add each. None of it needs JavaScript.

```csharp
[JsonDerivedType(typeof(Circle), "circle")]
[JsonDerivedType(typeof(Label), "label")]
public abstract record Shape;

public union Payment(Card, Cash);   // .NET 11
```

The choice is `[JsonDerivedType]`'s discriminator (the type's name without one), or the case's name. Changing it replaces
the row: what the two types share by name is kept, the rest is not. An item of a type nothing names is kept as it is,
and its row can only be removed. Every type needs a public parameterless constructor, or the list is left off the form
with `PLMB003`. A single property of a base type or union is still left off.

In your own page, `f.Variants` gives the rows, and `As<T>()` the field helpers when the row is a `T`:

```html
@foreach (var row in f.Variants(d => d.Shapes))
{
	@if (row.As<Circle>() is { } circle) { @circle.Input(c => c.Radius) }
	@if (row.As<Label>() is { } label) { @label.Input(l => l.Text) }
	@row.TypeSelect()
	@row.Remove()
}
@f.AddRow(d => d.Shapes)                  @* a button for each type *@
@f.AddVariant(d => d.Shapes, "circle")    @* or one *@
```
