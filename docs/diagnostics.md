# Diagnostics

Plumb reports what it can know at build time as `PLMB` diagnostics. An error stops the build, a warning does not. The ids are
stable: one never changes meaning, and a retired id is not reused. To silence a warning, put the id in `<NoWarn>`; an error
is the thing to fix.

| Id | Severity | What it says | What to do |
|---|---|---|---|
| [`PLMB001`](#plmb001) | error | A module's entity is not a record with an `Id` | Make it a record with a settable `Id` of the module's id type |
| [`PLMB002`](#plmb002) | error | `Update` declared without `Show` | Declare `Show`: an update starts from the stored value |
| [`PLMB003`](#plmb003) | warning | A property a form cannot edit | It is left off the form; use a type a form can edit, or leave it |
| [`PLMB004`](#plmb004) | error | An action name is not a plain literal | A string literal of lower-case words and dashes |
| [`PLMB005`](#plmb005) | error | A type is in no `[JsonSerializable]` | Use the quick fix, or add the types |
| [`PLMB006`](#plmb006) | error | Two modules over entities of one name | Rename one entity, or its module's entity type |
| [`PLMB007`](#plmb007) | error | A form's type is not constructible | A record with a public parameterless constructor and no `required` members |
| [`PLMB008`](#plmb008) | error | A query record is not constructible | The same, for a query record |
| [`PLMB009`](#plmb009) | warning | A query property a query string cannot fill | It keeps its default; use a scalar, an enum or a list of them |
| [`PLMB010`](#plmb010) | error | An id a route cannot carry | `IParsable`, or a record of `IParsable` values |
| [`PLMB011`](#plmb011) | warning | A composer nothing calls | Remove it, or use the model it composes |
| [`PLMB012`](#plmb012) | error | Two libraries add one page | Add a page of your own, or reference one library |
| [`PLMB013`](#plmb013) | warning | A slider without a range or a value | It is a number input; add `[Range]` and a non-nullable number |
| [`PLMB014`](#plmb014) | warning | Radios on something that is not an enum | It is the input its type gets |
| [`PLMB015`](#plmb015) | error | An action declared twice | Keep one |
| [`PLMB016`](#plmb016) | error | An operation given a body twice | Keep one |
| [`PLMB017`](#plmb017) | warning | An interface with no single implementation | Register one yourself, or mark it `External` |
| [`PLMB018`](#plmb018) | warning | A scoped service that keeps state | Mark it `Singleton`, or `Scoped` if that is meant |
| [`PLMB019`](#plmb019) | error | A page file one typo from a page's name | Rename it, or start the name with `_` |
| [`PLMB020`](#plmb020) | error | A page folder that is no module's | Rename the folder or the module |
| [`PLMB021`](#plmb021) | error | Two composers for one model | Keep one |
| [`PLMB022`](#plmb022) | error | Two static files with one name | Rename one, or give it another path with `Link` |
| [`PLMB023`](#plmb023) | error | A job name is not a plain literal | A string literal of lower-case words and dashes |
| [`PLMB024`](#plmb024) | error | A job declared twice in a module | Keep one, or name them apart |
| [`PLMB025`](#plmb025) | error | A cron expression that cannot be read | Fix the field the message names |

## PLMB001

The entity of `Module<T, TId, TService>` has to be a record with a property `Id` of the id type that can be set in a `with`
expression, because Plumb stamps the id on create and reads it on update. See [Modules](modules.md).

## PLMB002

`f.Update` without `f.Show`. An update loads the stored value, applies the body to it and saves the result, and the loading is
what `Show` declares. Declare both.

## PLMB003

A property of a form's record that a form cannot edit (a dictionary, say, or an interface-typed value). It is left off the form
and kept as it was on an edit. See [HTML](html.md).

## PLMB004

`f.Action(name)` needs the name as a literal, so the typed route (`NoteRoutes.Archive(id)`) can be written at build time. Lower
case, digits and dashes, starting with a letter.

## PLMB005

A module's entity, or `IReadOnlyList` of it, is not in any `[JsonSerializable]` of the project's `JsonSerializerContext`, so its
routes could not serialise it under NativeAOT. In an IDE the quick fix **Add the missing `[JsonSerializable]` types** adds all
of them at once. On the command line, add them by hand:

```csharp
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(IReadOnlyList<Note>))]
internal sealed partial class AppJson : JsonSerializerContext;
```

Then `AddModules().AddJson(AppJson.Default)`. An app that still gets past the build, because its context lives in another
project, stops at `MapModules()` naming the type.

## PLMB006

Two modules over entities with the same type name (in different namespaces). The typed routes are named after the entity, so they
would collide.

## PLMB007

The type of a form (an entity, or the input of an action) needs a value to start from and to copy: a record with a public
parameterless constructor and no `required` members.

## PLMB008

A query record (`f.List.Query<TQuery>()`) is built from the query string, so it needs a public parameterless constructor and no
`required` members.

## PLMB009

A property of a query record that a query string cannot fill (an object, say). It keeps its default.

## PLMB010

A module's id has to travel in a URL: `IParsable<T>`, or a record whose constructor takes only `IParsable` values that it has
properties for. See [Modules](modules.md).

## PLMB011

A composer (`IViewComposer<,>`) that nothing calls. Either its model is not one a page of yours uses, or it is dead code.

## PLMB012

Two referenced libraries both carry the same page (a `ShowPage` for one entity). Add your own, or reference only one.

## PLMB013

`[UIHint("range")]` takes a number that is not nullable and a `[Range(min, max)]`. Without both it renders as a number input.

## PLMB014

`[UIHint("radio")]` takes an enum. On anything else the property gets the input its type gets.

## PLMB015

An action name declared twice in one module. Item actions and uploads share `POST /{id}/{name}`; collection actions and downloads
have routes of their own, so only a real collision is reported. Without this the second crashed startup with a duplicate key.

## PLMB016

An operation (`List`, `Show`, `Create`, `Update`, `Patch`, `Delete`, `Events`) given a body more than once. Adding to it
(`f.Show.Deprecated(...)`, `.Authorize(...)`) is not a second body.

## PLMB017

`AddModules()` registers a module's service and, where there is exactly one implementation, what it takes. An interface with none
or several is not registered. Register the one you mean, or mark the interface `[PlumbService(PlumbLifetime.External)]` to say
that you do. Not reported for a type that one of your `AddSingleton`, `AddScoped` or `AddTransient` calls names.

## PLMB018

A service registered as scoped, which is what `AddModules()` does without an attribute, holds a collection in a field. Each request
gets a new instance, so what one request stored the next does not see. Mark it `[PlumbService(PlumbLifetime.Singleton)]`, or
`Scoped` to say that is meant. See [Modules](modules.md#services).

## PLMB019

A `.cshtml` in a module's folder or `Common` that is one edit from `ListPage`, `ShowPage`, `FormPage`, `Layout` or `ErrorPage`
without being one. Pages are found by exact name, so `ShowPages.cshtml` would be silently ignored. Rename it, or start the name
with `_` if it is not a page. See [HTML](html.md).

## PLMB020

A folder that is no module's, holds a page by one of those names, and is close to a module's folder (`Members/` beside
`MemberModule`). The page would never be used.

## PLMB021

Two composers for one model. Keep one. See [HTML](html.md).

## PLMB022

Two embedded static files whose generated names are the same (`a-b.css` and `a_b.css` would both be `Static.ABCss`). Rename one, or
give it another path with `Link`. See [Assets](assets.md).

## PLMB023

The name of `f.Schedule`, `f.FireAndForget` or `f.Background` is not a string literal of lower-case words, digits and dashes starting
with a letter (`"purge"`, `"export-file"`). The generator reads the name to write the typed key (`NoteJobsKeys.ExportFile`), which a
name it cannot see at build time would leave without one. See [Jobs](jobs.md).

## PLMB024

Two jobs of one module have the same name. A job's name is its identity: its runs are recorded by it, and its typed key is made of it,
so the second would replace the first. See [Jobs](jobs.md).

## PLMB025

A cron expression written as a literal (`f.Schedule("purge", "0 3 * * *")`, or `CronExpression.Parse("...")`) that
`CronExpression` cannot read. The message names the field and why: a number outside its range, a name that is not a month or a day,
the wrong number of fields, or `?`, `L`, `W` and `#`, which Plumb does not read. A cron that is not a literal is checked when the
app starts instead, and the error names the job. See [Jobs](jobs.md#schedules).
