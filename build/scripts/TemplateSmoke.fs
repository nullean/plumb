/// Installs the packed template, makes an app from it, builds that app against the packages just packed and sends it requests:
/// only this shows that the template, the versions written into it and what the packages bring along work together.
module TemplateSmoke

open System
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Http
open System.Text

let private expect (name: string) (condition: bool) =
    if not condition then failwithf "template smoke: %s" name
    printfn "  ok  %s" name

let private dotnet (work: string) (arguments: string list) =
    let start = ProcessStartInfo("dotnet", WorkingDirectory = work, UseShellExecute = false)
    arguments |> List.iter start.ArgumentList.Add
    // a package cache of its own: the packages under test must not come from, or stay in, the machine's
    start.Environment["NUGET_PACKAGES"] <- Path.Combine(work, "packages")
    match Process.Start start with
    | null -> failwith "could not start dotnet"
    | p ->
        use p = p
        p.WaitForExit()
        if p.ExitCode <> 0 then failwithf "template smoke: dotnet %s exited with %d" (String.concat " " arguments) p.ExitCode

let private requests () =
    use handler = new HttpClientHandler(AllowAutoRedirect = false)
    use client = new HttpClient(handler, BaseAddress = Uri "http://127.0.0.1:5938", Timeout = TimeSpan.FromSeconds 10.0)
    let send (method: HttpMethod) (path: string) (accept: string) (content: string option) =
        use request = new HttpRequestMessage(method, path)
        request.Headers.Add("Accept", accept)
        content |> Option.iter (fun c -> request.Content <- new StringContent(c, Encoding.UTF8, "application/json"))
        let response = client.Send request
        response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult()

    let rec ready attempts =
        try send HttpMethod.Get "/notes" "application/json" None
        with _ when attempts > 0 ->
            Threading.Thread.Sleep 200
            ready (attempts - 1)

    let status, body = ready 100
    expect "the list is JSON" (status = HttpStatusCode.OK && body.Contains "Read the brief twice")

    let status, _ = send HttpMethod.Post "/notes" "application/json" (Some """{"title":" "}""")
    expect "a broken rule is a 400" (status = HttpStatusCode.BadRequest)

    let status, body = send HttpMethod.Get "/notes/new" "text/html" None
    expect "the default form page is in the app's layout" (status = HttpStatusCode.OK && body.Contains "<nav>" && body.Contains "name=\"Title\"")

    let status, body = send HttpMethod.Get "/openapi/v1.json" "application/json" None
    expect "the API is described" (status = HttpStatusCode.OK && body.Contains "\"/notes/{id}\"")

let run (packages: string) (version: string) =
    // the real path: the temp folder is behind a symlink on macOS, and RazorSlices then names a page's class after the whole path
    let work =
        let here = Environment.CurrentDirectory
        Environment.CurrentDirectory <- Directory.CreateTempSubdirectory("plumb-template-").FullName
        let real = Environment.CurrentDirectory
        Environment.CurrentDirectory <- here
        real
    try
        let package = Path.Combine(packages, $"Nullean.Plumb.Templates.{version}.nupkg")
        let hive = Path.Combine(work, "hive")
        dotnet work [ "new"; "install"; package; "--debug:custom-hive"; hive ]
        // a dotted name, so both the namespaces and the file names are seen to follow it
        dotnet work [ "new"; "plumb"; "-n"; "Smoke.App"; "--debug:custom-hive"; hive ]
        let app = Path.Combine(work, "Smoke.App")
        File.WriteAllText(
            Path.Combine(app, "nuget.config"),
            $"""<configuration>
  <packageSources><clear /><add key="built" value="{packages}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="built"><package pattern="Nullean.Plumb" /><package pattern="Nullean.Plumb.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>""")
        dotnet work [ "build"; Path.Combine(app, "Smoke.App.slnx"); "-c"; "Release" ]

        let web = Path.Combine(app, "Smoke.App.Web")
        let start = ProcessStartInfo("dotnet", WorkingDirectory = web, UseShellExecute = false)
        start.ArgumentList.Add(Path.Combine(web, "bin", "Release", "net11.0", "Smoke.App.Web.dll"))
        start.Environment["ASPNETCORE_URLS"] <- "http://127.0.0.1:5938"
        start.Environment["NUGET_PACKAGES"] <- Path.Combine(work, "packages")
        use running =
            match Process.Start start with
            | null -> failwith "could not start the app"
            | p -> p
        try requests ()
        finally
            if not running.HasExited then
                running.Kill()
                running.WaitForExit()
    finally
        // a leftover in the temp folder is not worth failing over
        try Directory.Delete(work, true) with _ -> ()
