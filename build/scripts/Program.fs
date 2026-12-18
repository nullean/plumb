module Program

open System
open System.IO
open Nullean.Runna.Fs
open Proc.Fs

/// The build's targets; `./build.sh --help` lists them with these descriptions
type Target =
    /// clean known output locations
    | Clean
    /// runs build
    | Build
    /// runs build then tests
    | Test
    /// publishes examples/Jot/Jot.Web and examples/Split/Jot.Split.Api NativeAOT (trim/AOT warnings are errors), starts it and sends it requests
    | Aot
    /// builds and packs the NuGet packages
    | Pack
    /// runs the clean checkout check, tests, packs and validates the packages, then writes the public API changes since the last release
    | Release
    /// builds the public docs and serves them
    | Docs
    /// fails when the checkout has pending changes, unless --cleancheckout false (-c false) is given
    | Pristinecheck
    /// packs every package into .artifacts/build-output
    | Generatepackages
    /// checks every package was packed, carries its source generator, and passes the package validator
    | Validatepackages
    /// writes the public API changes since the previous release of every package already on nuget.org
    | Generateapichanges

/// A package that has never been published has nothing to compare the public API with, which is every package on a first release.
let private isOnNuget (package: string) =
    let url = $"https://api.nuget.org/v3-flatcontainer/{package.ToLowerInvariant()}/index.json"
    // anything but a 200, a failing curl included, means there is no previous release to compare with
    try
        shell {
            let! status = text $"curl -s -L -o /dev/null -w %%{{http_code}} {url}"
            return status = "200"
        }
    with _ -> false

[<EntryPoint>]
let main argv =
    let app = RunnaApp<Target>("./build.sh", None)
    let cleanCheckout =
        app.Option<bool>("--cleancheckout", short = "-c", desc = "skip the clean checkout check that guards the release target", defaultValue = true)
    let port = app.Option<int>("--port", desc = "port to serve the documentation on (default 8080)", defaultValue = 8080)
    let noServe = app.Flag("--noserve", desc = "build the documentation without serving it")

    // `-s` skips every dependency a target or command `requires`: `build -s` does not clean, `pack -s` only reports
    app.Bind <| function
        | Clean -> target [] {
              if Paths.Output.Exists then Paths.Output.Delete true
              sh $"dotnet clean -c Release" }
        | Build -> target [Clean] { sh $"dotnet build -c Release" }
        | Test -> target [Build] {
              for project in Paths.TestProjects do
                  // a project that does not build every framework (Examples.Tests: the apps it references are net11.0 only) runs on the ones it does
                  let! declared = text $"dotnet msbuild {project} -getProperty:TargetFrameworks"
                  let targets = declared.Split(';', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
                  for framework in Paths.Frameworks |> List.filter (fun f -> Array.contains f targets) do
                      sh $"dotnet run --project {project} -c Release --framework {framework}" }
        | Aot -> target [Build] {
              sh $"dotnet publish examples/Jot/Jot.Web -c Release -f net11.0"
              sh $"dotnet publish examples/Split/Jot.Split.Api -c Release -f net11.0"
              sh $"dotnet publish examples/Club/Club.Web -c Release -f net11.0"
              sh $"dotnet publish examples/Ledger/Ledger.Web -c Release -f net11.0"
              let binary (name: string) =
                  Path.Combine(
                      Paths.Root.FullName, ".artifacts", "publish", name, "release_net11.0",
                      if OperatingSystem.IsWindows() then name + ".exe" else name)
              // anything a native binary gets wrong fails the target
              AotSmoke.run (binary "Jot.Web")
              AotSmoke.runSpa (binary "Jot.Split.Api")
              AotSmoke.runClub (binary "Club.Web")
              AotSmoke.runLedger (binary "Ledger.Web") }
        | Docs -> target [] {
              // Builds docs/ the way the workflow does and serves the result.
              Documentation.build ()
              if noServe.Value then printfn "built; --noserve given, not serving"
              else Documentation.serve port.Value }
        | Pristinecheck -> target [] {
              let! changes = lines $"git status --porcelain"
              match cleanCheckout.Value, List.isEmpty changes with
              | _, true -> printfn "The checkout folder does not have pending changes, proceeding"
              | false, _ -> printf "Checkout is dirty but -c was specified to ignore this"
              | _ -> failwithf "The checkout folder has pending changes, aborting" }
        | Generatepackages -> target [Build] {
              let version = Versions.informational.Value
              // -o is required: UseArtifactsOutput defaults `dotnet pack` to .artifacts/package/release,
              // not Paths.Output, so validatepackages (which reads Paths.Output) would find nothing there.
              if not Paths.Output.Exists then Paths.Output.Create()
              let output = Paths.RootRelative Paths.Output.FullName
              sh $"dotnet pack -c Release -p:Version={version} -o {output}" }
        | Validatepackages -> target [Generatepackages] {
              Versions.restoreTools.Value
              // The DLL's baked-in AssemblyInformationalVersion carries the +hash suffix (it is what
              // generatepackages passed as -p:Version), so validation has to check against the same
              // value curb itself validates against, not the bare tag version.
              let version = Versions.informational.Value
              let packages = Directory.GetFiles(Paths.Output.FullName, "*.nupkg")
              let packedAs (name: string) (path: string) =
                  Path.GetFileName(path).StartsWith(name + "." + version.Split('+').[0], StringComparison.Ordinal)
              // a package that is missing is as much a failure as one that is wrong: every package this repository ships must have been packed
              let expected = Paths.mapProjectToNuget |> Map.toList |> List.map fst
              let missing = expected |> List.filter (fun name -> not (packages |> Array.exists (packedAs name)))
              if not missing.IsEmpty then failwithf "These packages were not packed: %s" (String.concat ", " missing)
              // each package carries its source generator as an analyzer; without it the package restores and builds, and then AddModules()
              // or AddHtml() does not exist for whoever installs it. The validator does not look at what else a package holds, so check here.
              // Nullean.Plumb.Assets also carries the targets that build and embed a frontend, lost the same quiet way
              for name in Paths.Libraries |> List.filter (fun n -> n <> "Nullean.Plumb.Proxy" && n <> "Nullean.Plumb.Auth" && n <> "Nullean.Plumb.Content" && n <> "Nullean.Plumb.Sqlite" && n <> "Nullean.Plumb.Testing") do
                  // "Nullean.Plumb.0.1.0" and not "Nullean.Plumb.Html.0.1.0"
                  let path = packages |> Array.find (packedAs name)
                  use zip = Compression.ZipFile.OpenRead path
                  let required =
                      [ $"analyzers/dotnet/cs/{name}.SourceGenerators.dll"
                        if name = "Nullean.Plumb.Assets" then
                            $"build/{name}.targets"
                            $"buildMultiTargeting/{name}.targets" ]
                  for file in required do
                      if not (zip.Entries |> Seq.exists (fun e -> e.FullName = file)) then
                          failwithf "%s does not contain %s" (Path.GetFileName path) file
              // The validator is a net8 tool that loads each package's assembly and its references, and a net11.0 assembly references System.Runtime 11, which an older runtime cannot
              // supply ("Could not load file or assembly 'System.Runtime, Version=11.0.0.0'"). Letting it roll forward to the newest runtime installed, previews included, is what lets it read them.
              // withEnv scopes the two variables to these commands; they no longer stay set for the rest of the build.
              shell {
                  use! _ = withEnv [ "DOTNET_ROLL_FORWARD", "LatestMajor"; "DOTNET_ROLL_FORWARD_TO_PRERELEASE", "1" ]
                  for package in packages |> Array.filter (packedAs Paths.TemplatePackage >> not) do
                      sh $"dotnet nupkg-validator validate {package} -v {version} -k {Paths.SignKey}"
              }
              // the template has no assembly to validate: use it instead
              TemplateSmoke.run Paths.Output.FullName (version.Split('+').[0]) }
        | Pack -> command {
              requires [Test; Generatepackages; Validatepackages] }
                  |> executes { printfn "Pack complete" }
        | Generateapichanges -> target [] {
              Versions.restoreTools.Value
              let version = Versions.current.Value
              let output = Paths.RootRelative Paths.Output.FullName
              for package in Paths.Libraries do
                  if not (isOnNuget package) then
                      printfn "%s: not on nuget.org yet, no previous public API to compare with" package
                  else
                      printfn "%s: public API changes since the previous release" package
                      let report = Path.Combine(output, $"breaking-changes-{package}.md")
                      // quoted: an unquoted | would pipe. UseArtifactsOutput puts a multi-targeted project's build in release_<tfm>
                      sh $"dotnet assembly-differ diff 'previous-nuget|{package}|{version}|{Paths.MainTFM}' 'directory|.artifacts/bin/{package}/release_{Paths.MainTFM}' -a --target {package} -f markdown --output {report}" }
        | Release -> command {
              requires [Pristinecheck; Pack; Generateapichanges] }
                     |> executes { printfn "Release complete" }

    app.RunAsync(argv).GetAwaiter().GetResult()
