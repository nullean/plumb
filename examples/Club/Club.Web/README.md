# Club

A members' directory, small enough to read in one sitting. It shows what Plumb does in the browser.

```bash
dotnet run --project examples/Club/Club.Web --urls http://localhost:5290
```

Open <http://localhost:5290>. The build needs Node, for the frontend in `frontend/`.

## What to try

| Where | Do | What does it | Code |
| --- | --- | --- | --- |
| Join | leave the name empty, type a bad email | attributes, checked by the browser | `Member.cs` |
| Join | pick the nickname `admin`, or the start of your email address | a rule only the server knows, asked as you type | `Member.Rules` |
| Join | move the slider, pick a date | `[UIHint("range")]`, `DateOnly` | `Members/FormPage.cshtml` |
| Join | add and remove instruments | rows without a reload | `Members/FormPage.cshtml` |
| A member | set two different passwords | an action with a record of its own | `SetPassword` |
| Members | type a name | search from the list's query record | `MemberSearch` |
| Members | scroll down | infinite scroll over `UsePaged` | `MemberStore.Page` |
| Members | `/members?sort=-joined&limit=10&total=true` as JSON | `Sort`, `Limit`, `Total` and the `Link` header; in HTML, sortable headers and, sorted, numbered pages | `MemberStore.Page` |
| Members | **Suspend** or **Remove** a row | actions in place, `hx-confirm` as an attribute | `Members/ListPage.cshtml` |

Block the scripts and everything still works, with whole pages.

One line in `Program.cs` turns it on: `EnhanceWithHtmx(o => o.InfiniteScroll = true)`. There is no layout and no
stylesheet, so the pages carry Plumb's default styles.

## Ask before writing

The same checks answer a JSON client:

```bash
curl -i http://localhost:5290/members/_validate -H 'Content-Type: application/json' \
  -d '{"name":"Ada","nickname":"admin","email":"ada@example.test","joined":"2026-01-01"}'
```

It answers 400 with the problem, or 204. Nothing is added either way.
