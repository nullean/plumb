using Nullean.Plumb;

namespace PlumbApp.Web.Modules.Home;

/// <summary>A slice with no entity maps its own routes.</summary>
public sealed class HomeModule : IModule
{
	public void AddRoutes(IEndpointRouteBuilder app) => app.MapGet("/", () => Results.Redirect("/notes")).ExcludeFromDescription();
}
