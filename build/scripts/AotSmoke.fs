/// Starts a published example app and checks what only a run can show: that the routes, the JSON metadata, the constraints,
/// the generated form readers and the .cshtml pages all survived trimming.
module AotSmoke

open System
open System.Diagnostics
open System.Net
open System.Net.Http
open System.Text
open System.Text.RegularExpressions

let private expect (name: string) (condition: bool) =
    if not condition then failwithf "AOT smoke: %s" name
    printfn "  ok  %s" name

let run (binary: string) =
    let url = "http://127.0.0.1:5937"
    let start = ProcessStartInfo(binary, UseShellExecute = false)
    start.Environment["ASPNETCORE_URLS"] <- url
    start.Environment["Remote"] <- url
    start.Environment["GitHub__ClientId"] <- "smoke"
    start.Environment["GitHub__ClientSecret"] <- "smoke"
    use app =
        match Process.Start start with
        | null -> failwithf "could not start %s" binary
        | p -> p
    try
        use handler = new HttpClientHandler(AllowAutoRedirect = false)
        use client = new HttpClient(handler, BaseAddress = Uri url, Timeout = TimeSpan.FromSeconds 10.0)

        let send (method: HttpMethod) (path: string) (accept: string) (content: HttpContent option) =
            use request = new HttpRequestMessage(method, path)
            request.Headers.Add("Accept", accept)
            content |> Option.iter (fun c -> request.Content <- c)
            let response = client.Send request
            response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

        let rec ready attempts =
            try send HttpMethod.Get "/notes" "application/json" None
            with _ when attempts > 0 && not app.HasExited ->
                Threading.Thread.Sleep 200
                ready (attempts - 1)

        let json (body: string) = Some(new StringContent(body, Encoding.UTF8, "application/json") :> HttpContent)
        let form (fields: (string * string) list) =
            Some(new FormUrlEncodedContent(dict fields) :> HttpContent)

        let status, body = ready 100
        expect "the list is JSON" (status = HttpStatusCode.OK && body.Contains "\"title\"")

        let status, body = send HttpMethod.Get "/openapi/v1.json" "application/json" None
        expect "the routes are described, with ids and the shape of warnings"
            (status = HttpStatusCode.OK && body.Contains "\"Notes.List\"" && body.Contains "NoticedOfNote" && body.Contains "HttpValidationProblemDetails")

        let status, _ = send HttpMethod.Post "/notes/remove-archived" "application/json" None
        expect "a client posts without a body or a token" (status = HttpStatusCode.NoContent)

        let status, body = send HttpMethod.Post "/notes" "application/json" (json """{"title":" "}""")
        expect "a broken rule is a 400 keyed by the JSON name" (status = HttpStatusCode.BadRequest && body.Contains "\"title\":[")

        let status, _ = send HttpMethod.Post "/notes" "application/json" (json """{"title":"native"}""")
        expect "a note is created" (status = HttpStatusCode.Created)

        let status, body = send HttpMethod.Get "/notes/new" "text/html" None
        expect "the default form page is HTML in the app's layout" (status = HttpStatusCode.OK && body.Contains "<nav>" && body.Contains "name=\"Title\"")
        let token = Regex.Match(body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value

        let script = Regex.Match(body, "<script type=\"module\" src=\"([^\"]+)\"").Groups[1].Value
        let status, _ = send HttpMethod.Get script "*/*" None
        expect "the page's head loads the embedded frontend" (script.StartsWith "/assets/" && status = HttpStatusCode.OK)

        let status, body = send HttpMethod.Post "/notes" "text/html" (form [ "__RequestVerificationToken", token; "Title", "" ])
        expect "a rejected form comes back with its message" (status = HttpStatusCode.UnprocessableEntity && body.Contains "A note needs a title.")

        let status, _ = send HttpMethod.Post "/notes" "text/html" (form [ "__RequestVerificationToken", token; "Title", "from a form" ])
        expect "an accepted form redirects" (status = HttpStatusCode.SeeOther)

        let _, list = send HttpMethod.Get "/notes" "text/html" None
        let id = Regex.Match(list, "href=\"/notes/([0-9a-f-]{36})\"").Groups[1].Value
        let status, body = send HttpMethod.Get $"/notes/{id}" "text/html" None
        expect "the replaced page renders" (status = HttpStatusCode.OK && body.Contains "class=\"note-body\"")

        let _, body = send HttpMethod.Get "/notes/new" "text/html" None
        expect "the last note read is linked from a cookie" (body.Contains "Last read: ")

        let status, _ = send HttpMethod.Post $"/notes/{id}/rename" "application/json" (json """{"title":"renamed"}""")
        expect "a policy is asked about the note" (status = HttpStatusCode.OK || status = HttpStatusCode.NoContent)

        let status, body = send HttpMethod.Get "/notes?q=nothing-is-called-this" "application/json" None
        expect "a query record is bound" (status = HttpStatusCode.OK && body = "[]")

        let status, body =
            send HttpMethod.Post "/notes" "text/html" (form [ "__RequestVerificationToken", token; "Title", "rows"; "_row", "add:Checklist" ])
        expect "a row is added to a nested list" (status = HttpStatusCode.OK && body.Contains "name=\"Checklist[n0].Text\"")

        let status, body = send HttpMethod.Get "/notes/events" "text/event-stream" None
        expect "notes arrive as events" (status = HttpStatusCode.OK && body.Contains "data: {\"id\":")

        let upload = new MultipartFormDataContent()
        upload.Add(new StringContent(token), "__RequestVerificationToken")
        upload.Add(new StringContent("milk\neggs\n"), "file", "list.txt")
        let status, _ = send HttpMethod.Post $"/notes/{id}/import" "text/html" (Some(upload :> HttpContent))
        expect "a file is uploaded" (status = HttpStatusCode.SeeOther)

        let _, body = send HttpMethod.Get $"/notes/{id}" "text/html" None
        expect "and what was in it is on the note" (body.Contains "<li>milk")

        let status, body = send HttpMethod.Get $"/notes/{id}/as-text" "*/*" None
        expect "a download writes the pipe" (status = HttpStatusCode.OK && body.Length > 0)

        use login = client.Send(new HttpRequestMessage(HttpMethod.Get, "/login"))
        let provider =
            match login.Headers.Location with
            | null -> ""
            | location -> location.ToString()
        expect "signing in goes to the provider" (login.StatusCode = HttpStatusCode.Redirect && provider.StartsWith "https://github.com/login/oauth/authorize")

        let status, body = send HttpMethod.Get "/remote/notes" "application/json" None
        expect "a request is forwarded" (status = HttpStatusCode.OK && body.Contains "from a form")

        let status, _ = send HttpMethod.Post "/remote/notes" "application/json" (json """{"title":"forwarded"}""")
        expect "with its body" (status = HttpStatusCode.Created)
    finally
        if not app.HasExited then app.Kill()

/// The published single-page app example: the frontend is in the binary, so its folder is not beside it.
let runSpa (binary: string) =
    let url = "http://127.0.0.1:5938"
    let start = ProcessStartInfo(binary, UseShellExecute = false)
    start.Environment["ASPNETCORE_URLS"] <- url
    // started away from the sources, so nothing can be read from them
    start.WorkingDirectory <- string (IO.Path.GetDirectoryName binary)
    use app =
        match Process.Start start with
        | null -> failwithf "could not start %s" binary
        | p -> p
    try
        use client = new HttpClient(BaseAddress = Uri url, Timeout = TimeSpan.FromSeconds 10.0)

        let get (path: string) (accept: string) =
            use request = new HttpRequestMessage(HttpMethod.Get, path)
            request.Headers.Add("Accept", accept)
            let response = client.Send request
            response, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

        let rec ready attempts =
            try get "/" "text/html"
            with _ when attempts > 0 && not app.HasExited ->
                Threading.Thread.Sleep 200
                ready (attempts - 1)

        let response, body = ready 100
        expect "the embedded index is served" (response.StatusCode = HttpStatusCode.OK && body.Contains "id=\"app\"")

        let script = Regex.Match(body, "src=\"(/assets/[^\"]+\\.js)\"").Groups[1].Value
        let response, _ = get script "*/*"
        expect "the hashed script is served to be kept"
            (response.StatusCode = HttpStatusCode.OK && string response.Headers.CacheControl |> fun c -> c.Contains "immutable")

        let response, _ = get "/new" "text/html"
        expect "a route of the browser's gets the index" (response.StatusCode = HttpStatusCode.OK)

        let response, _ = get "/api/nothing" "text/html"
        expect "an unknown API route stays a 404" (response.StatusCode = HttpStatusCode.NotFound)

        let response, _ = get "/api/notes" "application/json"
        expect "the API still answers" (response.StatusCode = HttpStatusCode.OK)
    finally
        if not app.HasExited then app.Kill()

/// The members' directory: what the browser features do with no reflection to fall back on.
let runClub (binary: string) =
    let url = "http://127.0.0.1:5939"
    let start = ProcessStartInfo(binary, UseShellExecute = false)
    start.Environment["ASPNETCORE_URLS"] <- url
    start.WorkingDirectory <- string (IO.Path.GetDirectoryName binary)
    use app =
        match Process.Start start with
        | null -> failwithf "could not start %s" binary
        | p -> p
    try
        use client = new HttpClient(BaseAddress = Uri url, Timeout = TimeSpan.FromSeconds 10.0)

        let send (method: HttpMethod) (path: string) (accept: string) (content: HttpContent option) =
            use request = new HttpRequestMessage(method, path)
            request.Headers.Add("Accept", accept)
            content |> Option.iter (fun c -> request.Content <- c)
            let response = client.Send request
            response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

        let rec ready attempts =
            try send HttpMethod.Get "/members" "text/html" None
            with _ when attempts > 0 && not app.HasExited ->
                Threading.Thread.Sleep 200
                ready (attempts - 1)

        let status, body = ready 100
        expect "the list has a search form with every choice, and the default styles"
            (status = HttpStatusCode.OK && body.Contains "class=\"search\"" && body.Contains "name=\"Suspended\"" && body.Contains "rel=\"stylesheet\" href=\"/_plumb/styles.")

        let sheet = (System.Text.RegularExpressions.Regex.Match(body, "href=\"(/_plumb/styles\\.[0-9a-f]+\\.css)\"")).Groups.[1].Value
        let status, css = send HttpMethod.Get sheet "text/css" None
        expect "the default styles are a file of their own" (status = HttpStatusCode.OK && css.StartsWith "@layer plumb")

        let status, body =
            send HttpMethod.Post "/members/_validate" "application/json"
                (Some(new StringContent("""{"name":"Ada","nickname":"admin","email":"a@example.test","joined":"2026-01-01"}""", Encoding.UTF8, "application/json")))
        expect "a validate route refuses what a rule refuses" (status = HttpStatusCode.BadRequest && body.Contains "the club's own")

        let status, body = send HttpMethod.Get "/members?sort=-experience,name&limit=3&total=true" "application/json" None
        expect "a list is sorted, sized and counted" (status = HttpStatusCode.OK && body.Contains "\"total\":200" && body.Contains "\"next\":\"3\"")
        let status, _ = send HttpMethod.Get "/members?sort=nope" "application/json" None
        expect "a field outside the whitelist is refused" (status = HttpStatusCode.BadRequest)

        let status, body = send HttpMethod.Get "/members?sort=-joined&limit=10&total=true" "text/html" None
        expect "the list has sortable headers and numbered pages" (status = HttpStatusCode.OK && body.Contains "aria-sort=\"descending\"" && body.Contains "aria-current=\"page\"" && body.Contains "200 in all")

        let status, body =
            send (HttpMethod "PATCH") "/members/1" "application/json"
                (Some(new StringContent("""{"bio":"Plays on Sundays."}""", Encoding.UTF8, "application/merge-patch+json")))
        expect "a merge patch changes one member and keeps the rest" (status = HttpStatusCode.OK && body.Contains "Plays on Sundays." && body.Contains "\"nickname\"")
        let status, _ =
            send (HttpMethod "PATCH") "/members/1" "application/json"
                (Some(new StringContent("""{"name":null}""", Encoding.UTF8, "application/merge-patch+json")))
        expect "a merge patch cannot clear what is required" (status = HttpStatusCode.BadRequest)

        let status, body = send HttpMethod.Get "/members/new" "text/html" None
        expect "the join form asks the server as it is filled in" (status = HttpStatusCode.OK && body.Contains "/members/_validate?field=Nickname")
    finally
        if not app.HasExited then app.Kill()


/// The Ledger example keeps its entries in SQLite: what a native binary has to get right is the native library next to it and the ADO.NET calls.
let runLedger (binary: string) =
    let url = "http://127.0.0.1:5941"
    let start = ProcessStartInfo(binary, UseShellExecute = false)
    start.Environment["ASPNETCORE_URLS"] <- url
    let file = IO.Path.Combine(IO.Path.GetTempPath(), $"ledger-smoke-{Guid.NewGuid():N}.db")
    start.Environment["Ledger__Database"] <- file
    start.WorkingDirectory <- string (IO.Path.GetDirectoryName binary)
    use app =
        match Process.Start start with
        | null -> failwithf "could not start %s" binary
        | p -> p
    try
        use client = new HttpClient(BaseAddress = Uri url, Timeout = TimeSpan.FromSeconds 10.0)

        let send (method: HttpMethod) (path: string) (headers: (string * string) list) (body: string option) =
            use request = new HttpRequestMessage(method, path)
            request.Headers.Add("Accept", "application/json")
            for (name, value) in headers do request.Headers.Add(name, value)
            body |> Option.iter (fun b -> request.Content <- new StringContent(b, Encoding.UTF8, "application/json"))
            let response = client.Send request
            response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

        let rec ready attempts =
            try send HttpMethod.Get "/entries" [] None
            with _ when attempts > 0 && not app.HasExited ->
                Threading.Thread.Sleep 200
                ready (attempts - 1)

        let status, body = ready 100
        expect "the table is made and the list is empty" (status = HttpStatusCode.OK && body = "[]")

        let status, body = send HttpMethod.Post "/entries" [] (Some """{"title":"Rent","text":"it's fine"}""")
        expect "a row is inserted and comes back with its id and version" (status = HttpStatusCode.Created && body.Contains "\"id\":1" && body.Contains "\"version\":1")

        let status, _ = send HttpMethod.Post "/entries" [] (Some """{"title":""}""")
        expect "a broken rule is a 400 before the database" (status = HttpStatusCode.BadRequest)

        let status, body = send HttpMethod.Put "/entries/1" [ "If-Match", "\"1\"" ] (Some """{"title":"Rent","text":"Feb"}""")
        expect "a replace with the current version bumps it" (status = HttpStatusCode.OK && body.Contains "\"version\":2")

        let status, _ = send HttpMethod.Put "/entries/1" [ "If-Match", "\"1\"" ] (Some """{"title":"Rent","text":"Mar"}""")
        expect "a replace with a stale version is a 412" (status = HttpStatusCode.PreconditionFailed)

        let status, body = send HttpMethod.Post "/tags" [] (Some """{"name":"monthly"}""")
        expect "a document store makes the row and its id" (status = HttpStatusCode.Created && body.Contains "\"id\":1")
        let status, body = send HttpMethod.Get "/tags" [] None
        expect "and lists it back" (status = HttpStatusCode.OK && body.Contains "monthly")
        let status, _ = send HttpMethod.Post "/tags" [] (Some """{"name":""}""")
        expect "a broken rule of a document is a 400" (status = HttpStatusCode.BadRequest)
    finally
        if not app.HasExited then app.Kill()
        if IO.File.Exists file then IO.File.Delete file
