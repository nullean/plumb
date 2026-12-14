/// Builds the public documentation locally, exactly as CI does (theme and landing page included), and serves it.
///
/// It builds the whole site and serves the output, rather than `docs-builder serve`, which renders pages on demand.
module Documentation

open System
open System.IO
open System.IO.Compression
open System.Net
open System.Net.Http
open System.Text
open System.Threading
open System.Threading.Tasks
open Proc.Fs


/// The sub-path GitHub Pages serves this repo from: empty when the site is hosted at a domain root. It has to agree with the
/// `prefix:` input in `.github/workflows/docs.yml` (absent when empty).
let PathPrefix = ""

let private docsSource = "docs"

/// docs-builder always writes here; the GitHub action does not make it configurable, so neither
/// does this.
let private htmlOutput = Path.Combine(".artifacts", "docs", "html")

// ─────────────────────────────  acquiring docs-builder  ─────────────────────────────

/// Cached under .artifacts rather than build/output, because `clean` deletes the latter and
/// re-downloading 24 MB after every clean build is a poor trade for one cached file.
let private toolPath =
    let exe = if OperatingSystem.IsWindows() then "docs-builder.exe" else "docs-builder"
    Path.Combine(".artifacts", "tools", exe)

let private archiveName () =
    let arch =
        match Runtime.InteropServices.RuntimeInformation.OSArchitecture with
        | Runtime.InteropServices.Architecture.Arm64 -> "arm64"
        | Runtime.InteropServices.Architecture.X64 -> "x64"
        | other -> failwithf "docs-builder ships no binary for %O" other
    if OperatingSystem.IsMacOS() then sprintf "docs-builder-mac-%s.zip" arch
    elif OperatingSystem.IsLinux() then sprintf "docs-builder-linux-%s.zip" arch
    elif OperatingSystem.IsWindows() then sprintf "docs-builder-win-%s.zip" arch
    else failwith "unsupported operating system for docs-builder"

/// docs-builder ships as a native binary, not a dotnet tool, so `dotnet tool restore` cannot bring
/// it in. The published install script wants to write to /usr/local/bin and asks for sudo; a build
/// target has no business doing that, so this pulls the same archive into .artifacts instead.
///
/// Delete .artifacts/tools/docs-builder to pick up a newer release, or set DOCS_BUILDER_VERSION to
/// pin one if a release ever breaks the build.
let ensureTool () =
    if File.Exists toolPath then toolPath
    else

    let archive = archiveName ()
    let version =
        match Environment.GetEnvironmentVariable "DOCS_BUILDER_VERSION" with
        | null | "" -> "latest"
        | v -> v
    let url =
        match version with
        | "latest" -> sprintf "https://github.com/elastic/docs-builder/releases/latest/download/%s" archive
        | v -> sprintf "https://github.com/elastic/docs-builder/releases/download/%s/%s" v archive

    printfn "docs-builder not cached, downloading %s" url
    Directory.CreateDirectory(nonNull (Path.GetDirectoryName toolPath)) |> ignore

    let zip = Path.Combine(Path.GetTempPath(), archive)
    use client = new HttpClient()
    client.Timeout <- TimeSpan.FromMinutes 5.0
    do
        use response = client.GetAsync(url).GetAwaiter().GetResult()
        response.EnsureSuccessStatusCode() |> ignore
        use file = File.Create zip
        response.Content.CopyToAsync(file).GetAwaiter().GetResult()

    let name = Path.GetFileName toolPath
    do
        use zipFile = ZipFile.OpenRead zip
        let entry =
            zipFile.Entries
            |> Seq.tryFind (fun e -> String.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
            |> Option.defaultWith (fun () -> failwithf "%s did not contain %s" archive name)
        entry.ExtractToFile(toolPath, true)
    File.Delete zip

    if not (OperatingSystem.IsWindows()) then
        File.SetUnixFileMode(
            toolPath,
            UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
            ||| UnixFileMode.GroupRead ||| UnixFileMode.GroupExecute
            ||| UnixFileMode.OtherRead ||| UnixFileMode.OtherExecute)

    printfn "docs-builder cached at %s" toolPath
    toolPath

// ─────────────────────────────  build  ─────────────────────────────

/// The landing page replaces the generated home page, so its `<base href>` has to name the same root the site is served from,
/// and the workflow's `prefix:` input has to agree with `PathPrefix`. Nothing but this check would notice either drifting.
let private checkLanding () =
    let landing = Path.Combine(docsSource, "plumb-landing.html")
    let expected = if PathPrefix = "" then "/" else sprintf "/%s/" PathPrefix
    let m = Text.RegularExpressions.Regex.Match(File.ReadAllText landing, "<base href=\"([^\"]*)\"")
    if not m.Success then failwithf "%s has no <base href>" landing
    if m.Groups[1].Value <> expected then
        failwithf "%s has <base href=\"%s\"> but the site builds for \"%s\"" landing m.Groups[1].Value expected
    let workflow = Path.Combine(".github", "workflows", "docs.yml")
    if PathPrefix = "" && File.Exists workflow && (File.ReadAllText workflow).Contains "prefix:" then
        failwithf "%s has a prefix: input but PathPrefix is empty" workflow

let build () =
    checkLanding ()
    let tool = ensureTool ()

    // The design-system layout is behind a feature flag, read from the environment only; the theme step needs it.
    Environment.SetEnvironmentVariable("FEATURE_NAVIGATION_PREVIEW", "true")

    shell {
        if PathPrefix = "" then sh $"{tool} build --path {docsSource}"
        else sh $"{tool} build --path {docsSource} --path-prefix {PathPrefix}"
    }

    if not (Directory.Exists htmlOutput) then
        failwithf "docs-builder reported success but %s does not exist" htmlOutput

    // The post-build steps the workflow runs too: the plumb theme, the animated header lockup, the landing page over the
    // generated index.html, and the fonts. A shell script (bash needed), shared with .github/workflows/docs.yml.
    shell { sh $"bash scripts/docs-finish.sh {htmlOutput} {PathPrefix}" }

// ─────────────────────────────  serve  ─────────────────────────────

let private contentType (path: string) =
    match Path.GetExtension(path).ToLowerInvariant() with
    | ".html" | ".htm" -> "text/html; charset=utf-8"
    | ".css" -> "text/css; charset=utf-8"
    | ".js" | ".mjs" -> "text/javascript; charset=utf-8"
    | ".json" -> "application/json; charset=utf-8"
    | ".svg" -> "image/svg+xml"
    | ".woff2" -> "font/woff2"
    | ".woff" -> "font/woff"
    | ".ttf" -> "font/ttf"
    | ".png" -> "image/png"
    | ".jpg" | ".jpeg" -> "image/jpeg"
    | ".gif" -> "image/gif"
    | ".webp" -> "image/webp"
    | ".avif" -> "image/avif"
    | ".ico" -> "image/x-icon"
    | ".txt" -> "text/plain; charset=utf-8"
    | ".xml" -> "application/xml; charset=utf-8"
    | ".wasm" -> "application/wasm"
    // Pagefind ships its search index as extensionless binary fragments.
    | _ -> "application/octet-stream"

let private write (response: HttpListenerResponse) (path: string) =
    response.ContentType <- contentType path
    let bytes = File.ReadAllBytes path
    response.OutputStream.Write(bytes, 0, bytes.Length)

let private notFound (response: HttpListenerResponse) (raw: string) =
    response.StatusCode <- 404
    response.ContentType <- "text/plain; charset=utf-8"
    let body = Encoding.UTF8.GetBytes(sprintf "404 %s" raw)
    response.OutputStream.Write(body, 0, body.Length)

/// When PathPrefix is empty the server serves from the root. When it is set the server strips the
/// prefix from the request path rather than staging output under a sub-directory (which would need
/// a copy or a symlink, and symlinks need privileges on Windows). Either way the bytes served are
/// exactly the bytes CI publishes.
let private handle (root: string) (context: HttpListenerContext) =
    let response = context.Response
    try
        try
            let raw = Uri.UnescapeDataString(match context.Request.Url with | null -> "/" | u -> u.AbsolutePath)

            let relative: string | null =
                if PathPrefix = "" then
                    raw.TrimStart('/')
                else
                    let mount = sprintf "/%s" PathPrefix
                    if raw = "/" || raw = "" then
                        response.Redirect(mount + "/")
                        null
                    elif raw = mount then
                        response.Redirect(mount + "/")
                        null
                    elif not (raw.StartsWith(mount + "/", StringComparison.Ordinal)) then
                        notFound response raw
                        null
                    else
                        raw.Substring(mount.Length).TrimStart('/')

            match relative with
            | null -> ()
            | relative ->
                let candidate = Path.GetFullPath(Path.Combine(root, relative))

                // Never serve anything outside the output directory, whatever the request asks for.
                if not (candidate.StartsWith(root, StringComparison.Ordinal)) then notFound response raw
                elif File.Exists candidate then write response candidate
                elif Directory.Exists candidate then
                    // A directory URL has to end in a slash, or every relative link inside the page
                    // it serves resolves one level too high.
                    if not (raw.EndsWith "/") then response.Redirect(raw + "/")
                    else
                        let index = Path.Combine(candidate, "index.html")
                        if File.Exists index then write response index else notFound response raw
                else notFound response raw
        with e ->
            response.StatusCode <- 500
            let body = Encoding.UTF8.GetBytes e.Message
            response.OutputStream.Write(body, 0, body.Length)
    finally
        response.OutputStream.Close()

let serve (port: int) =
    let root = Path.GetFullPath htmlOutput
    let url =
        if PathPrefix = "" then sprintf "http://localhost:%d/" port
        else sprintf "http://localhost:%d/%s/" port PathPrefix

    let listener = new HttpListener()
    listener.Prefixes.Add(sprintf "http://localhost:%d/" port)
    try listener.Start()
    with :? HttpListenerException ->
        failwithf "could not listen on port %d — it is probably already in use. Pass --port <n>." port

    printfn ""
    printfn "  documentation serving at %s" url
    printfn "  ctrl-c to stop; re-run './build.sh docs' to pick up edits"
    printfn ""

    // Opening a browser is the point of the command, and failing to is never worth stopping for.
    // Not on a build agent, though: there is no one to look at it, and no browser to look with.
    let headless =
        [ "CI"; "TF_BUILD"; "GITHUB_ACTIONS" ]
        |> List.exists (fun v -> not (String.IsNullOrEmpty(Environment.GetEnvironmentVariable v)))
    if not headless then
        try
            shell {
                if OperatingSystem.IsMacOS() then sh $"open {url}"
                elif OperatingSystem.IsWindows() then sh $"cmd /c start {url}"
                else sh $"xdg-open {url}"
            }
        with _ -> ()

    // Stopping the listener is what breaks GetContext out of its wait; a second cancel key press
    // would otherwise be needed to kill the process.
    let mutable running = true
    Console.CancelKeyPress.Add(fun e ->
        e.Cancel <- true
        running <- false
        listener.Stop())

    while running do
        try
            let context = listener.GetContext()
            Task.Run(fun () -> handle root context) |> ignore
        with
        // Both are thrown by the in-flight GetContext when Stop() runs from the cancel handler.
        | :? HttpListenerException -> ()
        | :? ObjectDisposedException -> ()

    (listener :> IDisposable).Dispose()
    printfn "stopped"
