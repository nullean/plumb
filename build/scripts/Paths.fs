module Paths

open System
open System.IO

let ToolName = "nullean-plumb"
let Repository = "nullean/plumb"
let MainTFM = "net10.0"
// Every TFM a multi-targeted project in this repo builds — kept in sync with the
// TargetFrameworks set in the root Directory.Build.props. `test` runs every test project once
// per entry here, so a regression on either fails the same gate.
let Frameworks = [ "net10.0"; "net11.0" ]
let SignKey = "b04a6ff7fe029dc7"

let IncludeGitHashInInformational = true

let Root =
    let mutable dir = DirectoryInfo(".")
    while dir.GetFiles("*.sln").Length = 0 && dir.GetFiles("*.slnx").Length = 0 do
        dir <- dir.Parent |> Option.ofObj |> Option.defaultWith (fun () -> failwith "no solution file found in any parent directory")
    Environment.CurrentDirectory <- dir.FullName
    dir

let RootRelative path = Path.GetRelativePath(Root.FullName, path)

let Output = DirectoryInfo(Path.Combine(Root.FullName, ".artifacts", "build-output"))

// The libraries: what has assemblies, and so a public API to validate and compare.
let Libraries =
    [ "Nullean.Plumb"
      "Nullean.Plumb.Html"
      "Nullean.Plumb.Proxy"
      "Nullean.Plumb.Assets"
      "Nullean.Plumb.Auth"
      "Nullean.Plumb.Content"
      "Nullean.Plumb.Sqlite"
      "Nullean.Plumb.Testing" ]

let TemplatePackage = "Nullean.Plumb.Templates"

// Every package this repository ships: the packable projects under src/ (each library carries its source generator, which is not a package of its own).
let mapProjectToNuget =
    Libraries @ [ TemplatePackage ]
    |> List.fold (fun (m: Map<string, string>) name -> m.Add(name, name)) Map.empty<string, string>

let buildOnlyPackages = Set.empty<string>

let mapNugetToProject =
    mapProjectToNuget
    |> Map.fold (fun (m: Map<string, string>) key value -> m.Add(value, key)) Map.empty<string, string>

let TestProjects =
    [ "tests/Nullean.Plumb.Tests"
      "tests/Nullean.Plumb.SourceGenerators.Tests"
      "tests/Nullean.Plumb.Examples.Tests" ]
