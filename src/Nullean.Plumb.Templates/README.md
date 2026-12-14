# Nullean.Plumb.Templates

A `dotnet new` template for a [Nullean.Plumb](https://github.com/nullean/plumb) app: a domain, its services and one web
host that answers HTML and JSON on the same routes. Trim and NativeAOT safe. Needs the .NET 11 SDK.

```sh
dotnet new install Nullean.Plumb.Templates
dotnet new plumb -n Acme.Notes
cd Acme.Notes
dotnet run --project Acme.Notes.Web     # http://localhost:5080
```
