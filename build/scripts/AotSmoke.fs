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
    finally
        if not app.HasExited then app.Kill()
