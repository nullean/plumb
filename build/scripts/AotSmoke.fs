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

        let status, body = send HttpMethod.Post "/notes" "application/json" (json """{"title":" "}""")
        expect "a broken rule is a 400 keyed by the JSON name" (status = HttpStatusCode.BadRequest && body.Contains "\"title\":[")

        let status, _ = send HttpMethod.Post "/notes" "application/json" (json """{"title":"native"}""")
        expect "a note is created" (status = HttpStatusCode.Created)

        let status, body = send HttpMethod.Get "/notes/new" "text/html" None
        expect "the default form page is HTML in the app's layout" (status = HttpStatusCode.OK && body.Contains "<nav>" && body.Contains "name=\"Title\"")
        let token = Regex.Match(body, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value

        let status, body = send HttpMethod.Post "/notes" "text/html" (form [ "__RequestVerificationToken", token; "Title", "" ])
        expect "a rejected form comes back with its message" (status = HttpStatusCode.UnprocessableEntity && body.Contains "A note needs a title.")

        let status, _ = send HttpMethod.Post "/notes" "text/html" (form [ "__RequestVerificationToken", token; "Title", "from a form" ])
        expect "an accepted form redirects" (status = HttpStatusCode.SeeOther)

        let _, list = send HttpMethod.Get "/notes" "text/html" None
        let id = Regex.Match(list, "href=\"/notes/([0-9a-f-]{36})\"").Groups[1].Value
        let status, body = send HttpMethod.Get $"/notes/{id}" "text/html" None
        expect "the replaced page renders" (status = HttpStatusCode.OK && body.Contains "class=\"note-body\"")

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

        let status, body = send HttpMethod.Get "/remote/notes" "application/json" None
        expect "a request is forwarded" (status = HttpStatusCode.OK && body.Contains "from a form")

        let status, _ = send HttpMethod.Post "/remote/notes" "application/json" (json """{"title":"forwarded"}""")
        expect "with its body" (status = HttpStatusCode.Created)
    finally
        if not app.HasExited then app.Kill()
