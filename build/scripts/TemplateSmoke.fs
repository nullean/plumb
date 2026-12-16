/// Installs the packed template, makes an app from it, builds that app against the packages just packed and sends it requests:
/// only this shows that the template, the versions written into it and what the packages bring along work together.
module TemplateSmoke

open System
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Http
open System.Text
open System.Text.RegularExpressions

let private expect (name: string) (condition: bool) =
    if not condition then failwithf "template smoke: %s" name
    printfn "  ok  %s" name

let private dotnetIn (work: string) (directory: string) (arguments: string list) =
    let start = ProcessStartInfo("dotnet", WorkingDirectory = directory, UseShellExecute = false)
    arguments |> List.iter start.ArgumentList.Add
    // a package cache of its own: the packages under test must not come from, or stay in, the machine's
    start.Environment["NUGET_PACKAGES"] <- Path.Combine(work, "packages")
    match Process.Start start with
    | null -> failwith "could not start dotnet"
    | p ->
        use p = p
        p.WaitForExit()
        if p.ExitCode <> 0 then failwithf "template smoke: dotnet %s exited with %d" (String.concat " " arguments) p.ExitCode

let private dotnet (work: string) (arguments: string list) = dotnetIn work work arguments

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

/// What the template adds around the code: a Dockerfile and a workflow that name the app's own projects, and that Docker or GitHub can read.
/// Nothing here needs Docker: it reads the files, and runs zizmor when it is installed.
let private extras (app: string) =
    let read (path: string) = File.ReadAllText(Path.Combine(app, path))
    let notRenamed (text: string) = not (text.Contains "PlumbApp")

    let docker = read "Dockerfile"
    expect "the Dockerfile follows the app's name" (notRenamed docker && docker.Contains "ENTRYPOINT [\"./Smoke.App.Web\"]")
    // a COPY of a path that is not there fails `docker build` with a message about the build context
    let copied =
        Regex.Matches(docker, @"^COPY (?!--from)(\S+)", RegexOptions.Multiline)
        |> Seq.map (fun m -> m.Groups[1].Value)
        |> Seq.toList
    expect "the Dockerfile copies files the app has" (not copied.IsEmpty && copied |> List.forall (fun c -> File.Exists(Path.Combine(app, c)) || Directory.Exists(Path.Combine(app, c))))
    expect "the Dockerfile runs a non-root user on a runtime-deps image" (docker.Contains "runtime-deps" && docker.Contains "USER $APP_UID")
    expect "the Dockerfile publishes NativeAOT" (docker.Contains "-p:PublishAot=true")
    let ignored = read ".dockerignore"
    expect "the build context leaves out build output" (ignored.Contains "**/bin/" && ignored.Contains "**/obj/")

    let workflowPath = Path.Combine(".github", "workflows", "ci.yml")
    let workflow = read workflowPath
    expect "the workflow follows the app's name" (notRenamed workflow && workflow.Contains "Smoke.App.Web")
    expect "the workflow builds, tests and publishes NativeAOT" (workflow.Contains "dotnet test" && workflow.Contains "-p:PublishAot=true")
    // an action by tag can move under the app: every one is a commit
    let uses = Regex.Matches(workflow, @"^\s*-?\s*uses: (\S+)", RegexOptions.Multiline) |> Seq.map (fun m -> m.Groups[1].Value) |> Seq.toList
    expect "the workflow pins every action to a commit" (not uses.IsEmpty && uses |> List.forall (fun u -> Regex.IsMatch(u, @"@[0-9a-f]{40}$")))
    expect "the workflow reads the repository and no more" (workflow.Contains "permissions:\n  contents: read")
    expect "no checkout leaves its credentials behind" (Regex.Matches(workflow, "actions/checkout@").Count = Regex.Matches(workflow, "persist-credentials: false").Count)

    // the linter is optional here (mise installs zizmor for this repository's own workflows); a finding fails the smoke
    for tool, arguments in [ "zizmor", [ "--min-severity"; "medium"; workflowPath ] ] do
        let start = ProcessStartInfo(tool, WorkingDirectory = app, UseShellExecute = false)
        arguments |> List.iter start.ArgumentList.Add
        let started = try Process.Start start |> Option.ofObj with _ -> None
        match started with
        | None -> printfn "  --  %s is not installed: workflow not linted by it" tool
        | Some p ->
            use p = p
            p.WaitForExit()
            expect $"{tool} accepts the workflow" (p.ExitCode = 0)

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
        // the tests project the template ships: it starts the app in memory and runs on Microsoft.Testing.Platform. From the app's own folder, where
        // its global.json is read: without that file `dotnet test` takes the VSTest path and does not know `--solution`
        dotnetIn work app [ "test"; "--solution"; "Smoke.App.slnx"; "-c"; "Release"; "--no-build" ]
        extras app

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
