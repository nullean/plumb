# Content pages

An app that is mostly modules still has pages that are only text: a guide, an about page, a changelog. `Nullean.Plumb.Content` serves a folder of Markdown
files as those, in the same layout as the modules' pages, with nothing generated and no module to write.

```csharp
var docs = app.MapContent("/docs", new PhysicalFileProvider(Path.Combine(builder.Environment.ContentRootPath, "Docs")), o => o.Title = "Documentation");
```

The files come from any `IFileProvider`: a folder, or files embedded in the assembly (`ManifestEmbeddedFileProvider`). They are read when
`MapContent` is called, and **in Development they are read again when one changes** (the provider's `Watch("**/*.md")`; a `PhysicalFileProvider` watches the folder): edit
a file and refresh. Elsewhere a change shows after a restart, because a deployed site's files do not change under it and a watch is a handle the operating system counts.
`o.ReloadOnChange = true` or `false` says it either way.

- **The whole site is swapped at once**: pages, list, feed, sitemap and `section.Pages` come from one reading, so a request sees the folder as it was or as it is, never half of a reload.
- **A reload that fails changes nothing**: a file being written, a folder that cannot be read, or anything else that goes wrong while reading is logged as a warning and the
  pages that were good stay; the next change tries again. It does not reach the file watcher's thread, where it would end the process.
- **Only a provider that says it changed is reloaded**: `ManifestEmbeddedFileProvider` never does, and a provider of your own that returns `NullChangeToken` is read once.

| Address | Answer |
|---|---|
| `/docs/` | the page `index.md` (if there is one), then a list of the pages with their descriptions |
| `/docs/intro` | `intro.md` in the app's layout, `ETag`ged and revalidated, with a `Link: rel="alternate"` to its Markdown |
| `/docs/intro.md`, or `Accept: text/markdown` | the Markdown as written, without the front matter |
| `/docs/guides/getting-started` | `guides/Getting Started.md`: an address is lower case words and dashes, whatever the file is called |

A file may start with front matter between `---` lines:

```markdown
---
title: Getting started
description: Where to start
date: 2026-03-01
order: 1
draft: true
---
```

Without a `title` the first `# heading` is used, then the file name. Pages are ordered by `order` (those without one last), then newest `date` first,
then title; a `draft: true` page is not served or listed. `docs.Pages` is that list for a layout's menu: `Title`, `Description`, `Date`,
`Url` (without the path base) and the `Html`.

## Code

Fenced code of a known language is coloured when the page is made, with no script and no dependency: `csharp`, `javascript`/`typescript`, `json`, `bash`, `sql` and `yaml` (and
their short names, `cs`, `js`, `ts`, `sh`, `yml`). Each comment, string, number and keyword is a `<span class="tok-comment">`, `tok-string`, `tok-number` or `tok-keyword`, and the
default stylesheet colours them for light and dark (and `pre` and `code` get a background and a monospace font); an app with a stylesheet of its own colours the classes its own way.
`o.Highlight = false` writes code as it was. It knows the shape of a language, not its grammar: a word is a keyword wherever it is, a string ends at its quote or at the end of the line,
and a language it does not know, or a block with none, is plain. Everything in the code is kept and escaped, so code cannot bring markup into a page, and `.md` and `text/markdown` are the file as written.

## What a file can say

Markdown with tables, task lists, heading ids and bare links. **HTML in a file is shown as text**, not run: whoever can edit a file or open a pull request can
not put a script in a page. If the files are yours alone, `o.AllowHtml = true` lets it through. Only the address is taken from a file name, and addresses are
only ever looked up in what was read, never opened, so `..` and the like find nothing.

## The sitemap

When the app has `app.MapSitemap()` (see [modules](modules.md)), the section's list page and each page, drafts left out, are in `/sitemap.xml` by themselves, as absolute addresses
from the request's host and path base. A page with a `date` in its front matter gets that as its `lastmod`; a page without one has none. Pages of your own that are not a module's
or a content folder's can join with `app.AddToSitemap([("/about", null)])`.

## The feed

Pages that have a `date` are an Atom feed (RFC 4287) at `{section}/feed.atom`, newest first, at most the latest 50: each entry is titled by the page, dated by its `date`, summarised
by its `description`, and linked by an absolute address from the request's host and path base. A folder with no dated page has no feed (a `404`). Its pages say so in their `<head>` (`<link rel="alternate" type="application/atom+xml">`), so a feed reader finds it from any page. Subscribe to it as is;
for a feed of your own pages, `AtomFeed.Render(title, selfUrl, entries)` writes one from `AtomEntry` records, with text escaped and what XML cannot hold dropped.

## What it does not do

No search: `Pages` has what is needed to write one. Pages are not translated by `WithTexts`; write them in the language they are for.
