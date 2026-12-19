---
navigation_title: HTML
---

# HTML

HTML for [Nullean.Plumb](modules.md) modules with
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

```html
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

```html
@inherits RazorSlice<Page>
<!DOCTYPE html>
<html lang="en"><head>@Model.Head<title>@Model.Title</title></head><body>@await RenderPartialAsync(Model.Body)</body></html>
```

Pages are found by exact folder and file name, so a typo would leave a default page answering where yours should. The build
says so instead. `PLMB019`: a file in a module's folder, or in `Common`, that is one typo from `ListPage`, `ShowPage`,
`FormPage`, `Layout` or `ErrorPage` (`ShowPages.cshtml`, `showpage.cshtml`). `PLMB020`: a folder that is no module's,
holding one of those names, and close to a folder that is (`Members/` beside `MemberModule`). A file that starts with `_`
is never a page, so `_ShowPages.cshtml` is how to keep a partial with a name like that.

`_ViewImports.cshtml` needs these two lines, or the app does not compile:

```html
@removeTagHelper *, Microsoft.AspNetCore.Mvc.Razor
@removeTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
```

## Scripts and styles

`@Model.Head` in your layout carries what htmx needs, followed by whatever is registered as `IHeadContent`.
[Frontend assets](assets.md) registers the tags of a Vite build, so naming its entry points is all a page needs:

```csharp
builder.Services.AddModules().AddHtml().AddAssets(a => a.Entry("src/main.ts"));
app.UseAssets();
```

For something of your own, register an `IHeadContent`. It is asked on every whole page, with the request at hand. An
htmx fragment has no head, so it is not asked for one.

```csharp
internal sealed class Canonical : IHeadContent
{
	public IHtmlContent Render(HttpContext context) =>
		new HtmlString($"<link rel=\"canonical\" href=\"{HtmlEncoder.Default.Encode(context.Request.Path)}\">");
}
```

```csharp
builder.Services.AddSingleton<IHeadContent, Canonical>();
```

## htmx

Plumb's pages work without JavaScript. Load htmx 2 (see above) and ask for it, and they do more:

```csharp
using Nullean.Plumb.Html;

builder.Services.AddModules().AddHtml().EnhanceWithHtmx();
```

- A button that adds, removes or changes the type of a row posts the form and replaces only the form, without a reload.
- An input asks the server about the form when it changes, and shows what the answer says.
- It adds the [validate routes](modules.md#validate-routes), which those checks use.

Without the script, or without `EnhanceWithHtmx()`, the same buttons post the form and show the whole page again.

### Checks as you type

A change posts the form to `{action}/_validate?field={name}`. The answer holds messages only, so no input is replaced and
the focus stays where it is. A message shows for the input that changed, for the others with something in them, and for the
form as a whole, so an empty input you have not reached yet stays quiet.

The messages come from the page itself, so a form page of your own is answered for the inputs it lays out. Show
`@f.Errors()` there, or a rule about the whole form has nowhere to show.

A rule the service checks itself, such as a unique name, still shows only on save. `aria-invalid` on an input is what it
was when the page was written: a live check changes the message, not the input.

To leave one input out: `@f.Input(n => n.Title, attributes: new() { ["hx-post"] = null })`.

### Actions in place

Name the element a button is about, by its id, and it acts without leaving the page:

```html
<tr id="note-@note.Id">
	<td>@note.Title</td>
	<td>@Model.Button(NoteRoutes.Archive(note.Id), "Archive", region: $"note-{note.Id}")</td>
</tr>
```

The button posts, is answered with the page it is on, and only that element is replaced. An element that is no longer on
the page, such as the row of a deleted note, goes away. The buttons of a default show page do this with `main`.

A refusal replaces nothing. Its messages show in `<div id="plumb-notices">`, as do the warnings of a change. That element is
an `aria-live="polite"` region, so a screen reader reads what lands in it, and a refusal is a focusable block with `autofocus`:
htmx moves the focus to what it swaps in that has it. htmx keeps the focus on a button or input through a swap only if it has an
`id`, which the buttons and inputs Plumb writes have. Plumb writes
that element where a layout says `@this.PlumbNotices()`, and otherwise at the top of the page. A layout declared by the
page itself (`IUsesLayout`) has to say it.

Without htmx the button posts and follows the redirect as before.

### Search and paging

The default list page of a module with `List.Query<T>()` gets a search form, one input per property of the query record.
A property called `Cursor` gets none, and neither does a list of values that has no `[AllowedValues]`. A `[Flags]` enum
and a list with `[AllowedValues]` get a group of checkboxes (see [Which input a property gets](#which-input-a-property-gets)). Typing replaces the results and updates the address, and a search
the rules refuse changes nothing and says why.

A paged list ends in a **Load more** row, which is replaced by the next page's rows. To fetch it as soon as it scrolls into
view:

```csharp
builder.Services.AddModules().AddHtml().EnhanceWithHtmx(o => o.InfiniteScroll = true);
```

### Sorted columns, the total and numbered pages

When the query record has a `Sort<TField>`, the default list page makes the header of each column named in the enum a link
to `?sort=` (its field ascending, then descending on the next click), keeping the other parameters and starting again on the
first page. It works without JavaScript, the cell says `aria-sort="ascending"` or `"descending"` and the link shows an
arrow. Other columns stay plain. With htmx the link swaps the results in place, as a search does, and the search form's
hidden fields follow, so a search after a click keeps the order.

When the service counted (`Paged<T>.Total`) the page says how many match in all. A cursor is opaque, so Plumb cannot
turn "page 3" into one on its own: a service whose cursor is a position it can compute says so with
`Paged<T>.Jump = new PageJump(current, size, page => ...)`, the cursor of each page (an empty text for the first). Then the
page has a numbered pager (the first and last page and two either side of this one, with **Previous** and **Next**) and
no **Load more**, as the pager is the way forward. Without a `Jump`, which is what a keyset cursor (the last id of the page
before) gives, the total shows and **Load more** and infinite scroll stay, plus a **Previous** link when the service set
`Paged<T>.Previous`. Without a total there is no pager, only that link.

A list page of your own calls `@Model.Header("name")` (or `Header("joined", "Joined on")`) in its `<tr>` of headers and
`@Model.Pager()` after the items, inside `id="plumb-results"`; `Model.Total` has the count. `More()` is empty when the
pager is numbered.

A list page of your own has the same two:

```html
@Model.Search()
<div id="plumb-results">
	<ul>
		@foreach (var note in Model.Items)
		{
			<li>@note.Title</li>
		}
		@Model.More(items: "ul > li")
	</ul>
</div>
```

`More` takes what a page adds (`"tbody > tr"` unless said), and for a table how many `columns` its row spans. Without htmx
the search form is submitted, and the link goes to the next page.

## Attributes of your own

Every helper that writes an element takes `attributes`: `Input`, `TextArea`, `Select`, `Checkbox`, `Submit`, `Remove`,
`AddRow`, `AddVariant`, `BeginForm` and `Model.Button`.

```html
@f.Input(n => n.Title, attributes: new() { ["placeholder"] = "A title", ["autocomplete"] = "on" })
@Model.Button(url, "Delete", attributes: new() { ["hx-confirm"] = "Delete this note?" })
```

One replaces what Plumb writes under the same name, and a `null` one takes it away. `name`, `id` and `value` are how a
posted form is read, so they cannot be set. On `Model.Button`, the `hx-` ones go on the form, which is what posts, and the
rest on the button. Values are encoded.

## Default styles

An app with no styles of its own still looks reasonable: the pages link a small stylesheet, light and dark. It is linked
only when the app has no `Common/Layout.cshtml` and no `IHeadContent` puts a stylesheet or a `<style>` in the head.

A layout of your own can ask for it with `@this.PlumbStyles()` in its `<head>`. All its rules are in `@layer plumb`, so any
rule of yours outside a layer wins, whatever its selector.

The sheet follows what the person asked their system for: `prefers-reduced-motion: reduce` shortens animations and
transitions, `forced-colors: active` keeps borders and the focus ring visible, and `color-scheme` follows light or dark. An
input is styled invalid with `:user-invalid`, so a required field is not red before anyone has touched it. Textareas size to
their content (`field-sizing`), headings balance their lines (`text-wrap`), and every rule uses logical properties
(`margin-inline-end`, `padding-inline`), so a right-to-left page needs no second sheet.

Inputs tell the browser what they are: `autocomplete` is `email` or `url` for those kinds, and for a property named
`FirstName`, `LastName`, `Phone`, `Username`, `PostalCode`, `City`, `Country`, `Organization` and a few others the token
that goes with it (otherwise `off`); a number gets `inputmode="numeric"` when it is whole and `"decimal"` when it is not. A search box (a list's text filter and a picker's search) is `type="search"` with `enterkeyhint="search"`, so a phone's keyboard says "search".

To have none:

```csharp
builder.Services.AddModules().AddHtml().WithoutDefaultStyles();
```

## Language and culture

Plumb's policy is deliberate, and it is **invariant**: numbers, dates and times in forms, the query string and JSON are written and
read with `CultureInfo.InvariantCulture`, which is what `<input type="number">`, `type="date"` and `datetime-local` send whatever the
user's locale (the browser shows the local format and posts the invariant one), and what an API client needs. Plumb's own words
(buttons, the notices and messages it writes) are English. Messages of your own rules are yours to write in any language.

What the app does say is the language of its pages:

```csharp
plumb.WithLanguage("nl");                                   // every page
plumb.WithLanguage(c => c.Request.Cookies["lang"]);         // for each request; null is "en"
```

It sets `<html lang>` in the default layout (a layout of your own writes `<html lang="@this.Language()">`), which a screen reader
pronounces by and a browser offers to translate by. Culture-aware parsing is not offered: a number a person types into a text field in
a locale that is not invariant is an error they are told about, not a guess.

### Dates on the default pages

A date, a date and time or a time on a default list or item page is a `<time datetime="2026-03-04">` around the text, so a screen reader, a crawler, a browser extension or a script that wants to show it in the
viewer's zone has the machine form (the value the form's input holds) and not only the text. Your own pages write what they like. Not done: showing it in the viewer's zone with `Intl` on the client: the value of a `DateTime` carries no
zone to convert from, and one script for it has to be allowed by the page's CSP.

### Translating the words of the default pages

```csharp
plumb.WithLanguage(c => c.Request.Cookies["lang"])
     .WithTexts((context, english) => Dutch.For(context).Get(english));   // null leaves the English
```

`WithTexts` is asked for each fixed word of the default pages by its English text: `New`, `Edit`, `Delete`, `Cancel`, `Save`, `All`,
`Back`, `Nothing here yet.`, `This cannot be undone.`, the headings of the forms, a list's title, the labels of fields and the
names of actions (`Close`, `Mark done`). Two have a blank, `{0}`, that Plumb fills in with the name: `Delete {0}?`, `New {0}` and `Edit {0}`. You
bring the lookup (a resource file, a dictionary, `IStringLocalizer`), so nothing in Plumb reads resources by reflection. Null or an empty answer
leaves the English; an answer is encoded like any text. The messages of your own rules and problems are yours to write where you write them, and the
markdown, CSV and JSON representations keep the field names. A page of your own (`ListPage`, `ShowPage`, a composer) writes its own
words.

## Markdown for agents and terminals

`Accept: text/markdown` (or `/notes/1.md`, with `WithFormatsInTheAddress()`) answers a show page as a heading and a line for each
field, and a list as a table whose first column links to the item, written from the same field information as the HTML pages.
Strings are escaped so a value is text and never markup, and stay on one line. It is for reading: a write, a problem or a stream
asked for as markdown is answered as JSON would answer it. A bare `*/*` still gets what it did before (HTML), and an HTML page of a
module says `Link: <...>; rel="alternate"; type="text/markdown"` so the format can be found. `Vary: Accept` is already on every answer.

## CSV for a spreadsheet

`Accept: text/csv` (or `/notes.csv`, with `WithFormatsInTheAddress()`) answers a list as a download: a header row of the field
labels and a row for each item (RFC 4180, `\r\n`), for the fields a page shows, without passwords. A streamed list is written as
it comes. A spreadsheet runs a cell that starts with `=`, `+`, `-` or `@` as a formula, so Plumb writes such a cell with a leading
`'`: what a person typed is never code when the file is opened. A write or a problem asked for as CSV is answered as JSON would answer it.

## Faster navigation

The default styles cross-fade between pages (`@view-transition { navigation: auto }`), unless the person asked for reduced
motion; a browser without view transitions just navigates. Your own stylesheet can name regions with `view-transition-name` to
animate them separately.

```csharp
builder.Services.AddModules().AddHtml().WithPrefetch();
```

`WithPrefetch()` has a browser that supports speculation rules (Chrome and Edge; others ignore it) fetch the page a link leads
to when the pointer rests on it, so the click is nearly instant. It is a `Speculation-Rules` header on every HTML page and a
small file at `/_plumb/prefetch.json`, not an inline script, so `script-src 'self'` allows it. Links with `rel="nofollow"`,
`data-no-prefetch` or `download` are left alone. Only `GET` is fetched, which relies on a `GET` having no side effects.

## Confirming a delete

On the default show page, Delete opens a popover with the question and the form that posts the delete (with the antiforgery token
and the `_version` the item was shown with), and a Cancel button. It is the platform's `popover`: Escape, a click outside and
focus return come with it and no script is involved. A browser without popovers shows the same block in the page, which still
deletes. `GET /notes/1/delete` is still the confirm page, for a link of yours or a browser that follows one.

## Content security policy

The default styles are a `<link rel="stylesheet">` to a file Plumb serves itself, at `/_plumb/styles.<hash>.css`, so a policy
of `style-src 'self'` allows them. The name carries a hash of the sheet and the answer says `Cache-Control: public,
max-age=31536000, immutable`: a browser fetches it once, and a new version of Plumb is a new address. `AddHtml()` answers
it before the rest of the pipeline, so nothing has to map it, and it works under a path base. It is a cheap alternative
to a nonce, which would need your policy and Plumb to agree on a value for every response.

Nothing else Plumb writes is inline. It writes no `<script>`, no `style=""` and no event attribute such as `onclick`.
The `hx-` attributes are plain data: `hx-headers` is JSON and `hx-trigger` has no filter expression, so htmx needs
no `eval` (`hx-on`, `js:` values and trigger filters are what do). A policy that holds for a page of Plumb's:

```text
Content-Security-Policy: default-src 'self'
```

Two things outside Plumb's own markup can still be inline:

- htmx adds a `<style>` of its own for `htmx-indicator`. Under this policy the browser refuses it, so an element
  with the `htmx-indicator` class stays visible. Set `includeIndicatorStyles` to `false` in `htmx-config` to stop the error.
- `Nullean.Plumb.Assets` writes an inline `<script>` that reloads the page, but only while the app serves a frontend
  build from disk and not from the assembly. A published app does not.

## Layouts

`Notes/Layout.cshtml` is the layout of everything `NotesModule` renders, its default, error and confirm pages included,
instead of `Common/Layout.cshtml`.

A page can bring layouts of its own instead, with RazorSlices' `IUsesLayout`, nested as deep as you like and across
assemblies. Plumb then renders the page in those and in none of its own. Plumb's two layouts can declare `IUsesLayout`
too, so the default pages sit in the same outer layout as yours.

```html
@inherits RazorSlice<ShowModel<Note>>
@implements IUsesLayout<_Section, SectionModel>
@functions {
	public SectionModel LayoutModel => new(Model.Item.Title);
}
<main>@Model.Item.Body</main>
```

```html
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

## What a page says about itself

A page describes itself from the item it shows. Implement `IHasPageMeta` on the item (or on a composer's view model) and its
show page gets the title, description, canonical address, Open Graph tags, `noindex` and JSON-LD, with nothing else to wire:

```csharp
public sealed record Note : IHasPageMeta
{
    public int Id { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";

    [JsonIgnore]   // it is for the page, not for the API
    public PageMeta? Meta => new()
    {
        Title = Title,
        Description = Body.Length > 160 ? Body[..160] : Body,
        Canonical = $"https://example.test/notes/{Id}",
        Type = "article",
    };
}
```

Everything is encoded where it is written. `Title` replaces the module's title in `<title>`, so a layout that writes
`@Model.Title` and `@Model.Head` needs no change. A page with no `Meta` is as it was. `JsonLd` is JSON text, written as a data
block, which a policy of `script-src 'self'` does not block; a `<` in it is escaped so it cannot close the block. Give
`Canonical` and `Image` as absolute addresses, since a crawler does not know your host.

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
module's problem details, are left as they are. A client that does not ask for HTML is answered with problem details by `AddModules()`
(`AddModules().WithoutStatusCodePages()` keeps your own).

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

```html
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
- `PLMB021`: two composers for one model. `PLMB011`: a composer nothing calls.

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
A field the form did not send keeps the stored value on an edit. Forms edit strings, numbers, booleans, enums, dates
and times, records made of those, and lists and arrays of either. Anything else is left off the form with warning
`PLMB003`, as is a record inside itself. `[Constraints]` on a nested record puts its errors beside the field, under the
same path the API reports (`Lines[0].Sku`).

## Validation in the browser

Inputs carry what the property's DataAnnotations say, so a browser checks it before anything is posted. No JavaScript is
needed.

| Annotation | On the input |
| --- | --- |
| `[Required]` | `required` |
| `[StringLength]`, `[MinLength]`, `[MaxLength]` on a string | `minlength`, `maxlength` |
| `[Range]` on a number | `min`, `max` |
| `[RegularExpression]` | `pattern` |
| a whole number type | `step="1"` |

The server checks everything again, with the rules of `Nullean.Entities`. Those are `[Constraints]` on the type and the
annotations it reads, so give the type `[Constraints]`: without it the browser is the only one that checks.

- A list row and an optional record are dropped or read as null when left blank, so their inputs are never `required`.
  Their other rules still hold for what is typed in them.
- A checkbox is never `required`: `[Required]` on a `bool` does not mean "must be checked".
- A `pattern` is written in the browser's dialect, and only when it means the same there. `\w`, `\b`, `\p`, named groups,
  inline options and class subtraction are left to the server.
- `[Range(typeof(DateOnly), …)]` and the other typed ranges are left to the server.
- `<form novalidate>` turns the browser's checks off for a form of your own.

## Which input a property gets

The type picks the input: a number, a checkbox, a select for an enum, and the browser's own pickers for `DateOnly`,
`TimeOnly`, `DateTime` and `DateTimeOffset`. Annotations pick the others.

### Time zones

A `datetime-local` input has no offset. Left alone, a `DateTimeOffset` is typed and shown in the offset it already has, and a
new one in UTC, so a user in Amsterdam who types 09:00 stores 09:00Z. `WithTimeZone` says what time zone the user of a
request is in, from a claim, a cookie or anything else the request has:

```csharp
builder.Services.AddModules().AddHtml().WithTimeZone(context =>
	context.Request.Cookies["tz"] is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null);
```

A page can set that cookie from `Intl.DateTimeFormat().resolvedOptions().timeZone`. A form then shows a `DateTimeOffset` in
that zone and reads what is typed in it, with the offset the zone has on that day, so 09:00 in Amsterdam is `+01:00` in
winter and `+02:00` in summer. A time the zone skips when its clocks go forward is a value that is not valid. Where the
function returns null the offset the value had stays. A `DateTime` is a clock time and is not converted. The zone
needs tz data on the host, which a slim container image may not have. This is about time, not culture.

| Annotation | Input |
| --- | --- |
| `[EmailAddress]`, `[DataType(DataType.EmailAddress)]` | `email` |
| `[Url]`, `[DataType(DataType.Url)]` | `url` |
| `[DataType(DataType.MultilineText)]`, or a length over 200 | `textarea` |
| `[DataType(DataType.Password)]` on a string | `password` |
| `[DataType(DataType.Date)]` on a `DateTime` | `date`: the day changes, the time stays |
| `[UIHint("range")]` with `[Range(min, max)]` on a number | `range`, a slider |
| `[UIHint("radio")]` on an enum | one radio per member |
| a `[Flags]` enum | one checkbox per flag |
| `[AllowedValues("a", "b")]` on a list or array of strings | one checkbox per value |

```csharp
[DataType(DataType.Password), MinLength(12)]
public string Password { get; init; } = "";

[DataType(DataType.Date)]
public DateTime Born { get; init; }

[UIHint("range"), Range(0, 10)]
public int Experience { get; init; }
```

### What `[Display]` says

All of `[Display]` is read at build time:

| `[Display(...)]` | In the form |
| --- | --- |
| `Name` | the label (otherwise the property's name in words) |
| `Description` | help text under the input, tied to it with `aria-describedby` |
| `Prompt` | the `placeholder` of a text-like input (not a select, checkbox, slider or date) |
| `GroupName` | a `<fieldset>` with a `<legend>`; fields next to each other with the same name share one |
| `Order` | where the field goes; lower first, and a field without one keeps its declared place after those that have |

```csharp
[Display(Name = "Nickname", Description = "What others see.", Prompt = "ada", GroupName = "Contact")]
public string Nick { get; init; } = "";
```

A password is never written into a page: not into its input, not after a rejected post, and not on a show page or a
list. Left blank on an edit it keeps the stored value, and it is `required` only for something new.

That has a consequence. The service is then handed the stored value, which it cannot tell from a new one, so hashing it
again would break it. For credentials, give the change an action with a record of its own, such as
`f.Action<SetPassword>("set-password")`. The JSON side serializes the property like any other.

A radio group and a checkbox group are a `<fieldset>` with a `<legend>` and a `<label>` around each input, so they work
with a screen reader and without JavaScript. A nullable enum gets a radio for `(none)`. A checkbox group sends a hidden
empty value first, so that no box checked means none chosen and not "the form did not show it". A post is refused with
`That is not a valid value.` when it names a member, flag or value the property does not have, and the form comes back
with the other choices as they were checked.

- A `[Flags]` enum gets a box for each member with one bit set. The zero member and members that combine others are left
  off, and two names for one value show the first. Posting `Read` and `Write` sets both. The page that shows the value
  says `Read, Write`.
- A list or array of strings becomes a group only when it has `[AllowedValues]`. Without it, it stays a row of text per
  item. The choices are the attribute's, and the form refuses a value that is not one of them. Nothing else checks
  them, and a `Validator` that runs over every property compares the whole list with the values and refuses it, so keep
  such a type out of one.
- `[UIHint("radio")]` on anything but an enum is warning `PLMB014`, and the property gets the input its type gets.
  On a `[Flags]` enum the hint is not needed: it is boxes already.
- The search form takes the same two on a query record: `string[] Genre` with `[AllowedValues]`, and a `[Flags]` enum
  (read from `?Access=Read&Access=Write` or `?Access=Read,Write`).

A slider always has a value, so a nullable number, or one with no `[Range]`, stays a number input (`PLMB013`). It shows
no number beside it, which would take script:

```js
customElements.define('range-value', class extends HTMLElement {
	connectedCallback() {
		const input = this.querySelector('input[type=range]'), output = document.createElement('output')
		const show = () => (output.value = input.value)
		input.addEventListener('input', show)
		this.append(output)
		show()
	}
})
```

```html
<range-value>@f.Input(m => m.Experience)</range-value>
```

`Nullean.Entities` does not check `[EmailAddress]` or `[Url]` (`NECG010`), so the server accepts what a browser refuses.
Where that matters, use `[RegularExpression]` or a constraint.

## Picking a key by name

A foreign key is a number or a string, and a person should not have to know it. Say where the choices of a property come from and its input becomes a
`<select>` of their names, which works without script:

```csharp
builder.Services.AddModules().AddJson().AddHtml()
	.WithChoices<Booking>(nameof(Booking.RoomId), async (services, cancellation) =>
		[.. (await services.GetRequiredService<RoomStore>().All(cancellation)).Select(room => new Choice($"{room.Id}", room.Name))]);
```

The form posts the key, so the module, its client and its JSON are as they were. Show and list pages write the name where they showed the key, and the key
itself when it is none of the choices (a room that has since gone). The choices are read for the pages that show the property only, each time one is
written: keep the function cheap, or cache what it reads. The select offers what exists, and a post can still say anything, so the module's own rules
check that a key is one of them.

A choice can say where the thing is: `new Choice("2", "Boardroom") { Url = "/rooms/2" }`. Show and list pages then write the name as a link to it (the form still offers a
name to pick). Only a path from the root or an `http(s)` address is made a link: `javascript:`, `data:`, `//host` and a relative path are written as plain text, so a
choice made from data that a user can edit cannot become a script in a page. In a list, the first column stays the link to the item.

### A long list: search as you type

A select of five thousand rooms is not a form. Register the property with a search instead: the form lists a first page, the choice the record has, and, with
`EnhanceWithHtmx()`, a box above the select that narrows it as a person types:

```csharp
builder.Services.AddModules().AddJson().AddHtml().EnhanceWithHtmx()
	.WithChoiceSearch<Booking>(nameof(Booking.RoomId),
		first:  (services, ct) => services.GetRequiredService<RoomStore>().Popular(ct),             // the choices before anything is typed
		find:   (services, key, ct) => services.GetRequiredService<RoomStore>().Find(key, ct),      // the choice for a key, null when there is none
		search: (services, text, ct) => services.GetRequiredService<RoomStore>().Search(text, ct)); // what matches; at most 50 are used
app.MapModules();
app.MapChoiceSearch();   // /_choices/{type}/{property}?q=  (add .RequireAuthorization() where the pages need a sign in)
```

- **The select is still the field**: the form posts the key as before, so the module, its JSON and its checks are as they were, and without script the form is the select
  of `first` (plus the record's own choice, which `find` supplies and show and list pages use for the name).
- **Giving up on a search changes nothing**: the answer to a search starts with the record's own choice, selected.
- **The box posts nothing** (it belongs to a form that does not exist), asks after a quarter of a second without typing, and is limited to 100 characters; the answer is
  at most 50 options, HTML-encoded, whatever the app's search returns.
- **It names other records to whoever may call it**, so `MapChoiceSearch()` is a route like any other: protect it as you protect the pages.
- **Types are told apart by name** (`Booking`, not its namespace): two registered types with the same name share the route.

Not done: a property of a nested record's own type, and a box that is more than a narrowed select (no keyboard-navigable popup).

## Nested records and lists

A nested record is a group of fields; a nullable one left blank is null. A list is a row per item with buttons that add
and remove rows. They post the form and show it again without saving, so they need no JavaScript. A row keeps what the
form does not show when other rows are removed, and a new row left blank is dropped. Up to 200 rows; `FormOptions`
limits how many fields a form may post.

In your own page, `f.Input(n => n.Ship.City)` writes one field further down, `f.Input(n => n.Lines)` a whole list, and
`f.Rows` lets you lay a row out yourself:

```html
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

## llms.txt

```csharp
app.MapLlmsTxt("Acme shop", "Products and orders of the Acme shop.");
```

`/llms.txt` is a markdown index for agents: a heading, a one-line summary and, for each module, the `GET` routes that anyone may call, as links
(`/products/{id}` is written as the template it is). A route that needs a signed-in user, a role or a policy on its endpoint is left out, so the
file never names something a stranger cannot fetch; a policy that is decided per item (`Authorize` on `Show`) is still listed, as the endpoint
itself is open. The `/new`, `/edit` and `/delete` forms and the validation and inspector routes are left out. Each page of a module is also
available as markdown with `Accept: text/markdown` or the `.md` extension. Title and summary must be one line, and the call throws when they are not.

## Row actions menu

A list page with something to do to a row (edit, an action, delete) ends each row with a button that opens a popover menu, with no script:
`Escape`, a click outside and focus on closing come from the platform, and a browser without popovers shows the menu in the cell, which still
works. Each row offers what its own item allows: an action whose `When` refuses that row, or a policy the user does not meet, is not in its menu,
so the page never offers what the endpoint would refuse. That asks the question once for each row of the page, which is why only the default
list page does it; a list page of your own reads `model.Rows` (what is allowed for each item, in the order of `model.Items`) or `model.Allowed`. A delete in the menu is a link to the confirm page, so it is never one click from a list. A list with
nothing to do to its rows has no menu column.

## An installable app

```csharp
plumb.WithInstallable(o =>
{
    o.Name = "Jot notes";
    o.ShortName = "Jot";
    o.ThemeColor = "#0b5fff";
    o.Icons.Add(new AppIcon("/icons/192.png", "192x192"));
    o.Icons.Add(new AppIcon("/icons/512.png", "512x512") { Maskable = true });
});
```

This serves `/manifest.webmanifest` (name, start URL and scope under the app's path base, colours, display mode, icons), a service worker at
`/sw.js` and the file that registers it, and puts `<link rel="manifest">`, the theme colour and the registering script into the head of every
page. A browser then offers to install the app, and it opens in its own window.

The worker does one thing: it keeps a small **offline page** (`/_plumb/offline`, the app's name and `OfflineMessage`, translated by `WithTexts`)
and shows it when a page cannot be reached. It caches nothing else, on purpose: a page or an API answer is never served stale, and there is no
cache to invalidate. Offline use of the app's own data is a different feature that this does not claim to be. The worker file is `no-cache`, so a
new one is picked up on the next visit, and the offline cache is named after the message so a change drops the old one.

Browsers want icons of 192x192 and 512x512 before they offer the install; Plumb cannot make PNGs, so without icons you get the colours and
the offline page but no prompt. A service worker needs HTTPS, except on `localhost`. A mistake in the options (no name, a colour that is not
`#rrggbb`, an icon on another scheme or host, a display mode the manifest does not know) stops the app when it starts, since a browser would
silently ignore the manifest.

Not part of this: passkeys (#153 asks for them next to local accounts, and a WebAuthn verifier is not something to write without a vetted
library) and Web Push.

## Links in the head

`context.AddHeadLink("alternate", "application/atom+xml", "/blog/feed.atom", "Blog")` adds a `<link>` to the `<head>` of the page that request is answered with (the layout writes it
with `@Model.Head`). The values are encoded, and an address that is not a path from the root or an `http(s)` one is refused with an `ArgumentException`: write the path base
yourself, as the address is written as given. Content folders use it for their feed.

## A file on a record's own form

A property of type `StoredFile` is a file input on the record's form:

```csharp
public sealed record Snapshot
{
	public int Id { get; init; }
	[Required] public string Title { get; init; } = "";
	public StoredFile? Photo { get; init; }          // [Required] makes the input required until there is one
}

builder.Services.AddModules().AddJson().AddHtml().WithFiles("/var/lib/app/files", o => o.MaxBytes = 5_000_000);
app.MapFiles();                                       // /files/{key}; add .RequireAuthorization() to keep them to signed-in users
```

- **The form posts `multipart/form-data`** (the generated form says so, including for htmx), with the antiforgery token as a field, as before. The record keeps a `StoredFile`
  (`Key`, `FileName`, `ContentType`, `Length`), not the bytes, which a store keeps: `LocalFileStore` is a folder, and `IFileStore` is the seam for a bucket or a database.
- **On an edit, no file chosen keeps the one there was**; a new one replaces it, and once the edit is stored the old file is deleted (`IFileStore.DeleteAsync`). A form that is refused deletes the files it was sent, so a bad post leaves nothing behind. Files of records that are deleted are not removed: a record's `Delete` is yours to hook.
- **The form says what it takes**: a file over `MaxBytes` (10 MB by default) is a `413` and nothing is kept; a file posted under a name that is not a file field of the form
  is ignored, and a text field cannot name a file: only what went through the store is believed. The form's own limits (`FormOptions`, 128 MB for a multipart body) still apply
  first, so lower them if files are small.
- **Files are served as downloads and nothing else**: `Content-Disposition: attachment`, `X-Content-Type-Options: nosniff`, a policy that lets nothing run, and
  `application/octet-stream` whatever the browser said it was, because an uploaded file is not to be trusted to be what it says. The key is random, so the address is not
  guessable, but it is open to whoever has it. A file that must not be shared by link wants `RequireAuthorization()`, and for a policy per record, your own route that checks the record.
- **The JSON of the entity carries the same four values**, so a client that sends JSON can set a key itself: a client that knows another record's key can point at its file. Treat the
  key as a capability, and keep sensitive files behind a route of your own.
- **In tests**: `host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Dawn")], ("Photo", "dawn.png", "image/png", bytes))`.

Not done: a file inside a nested record or a row of a list, an image preview, and an input that takes several files.
