using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

// A sign-in scheme that redirects suits a browser and nobody else. Only a module's endpoints are touched: what the app maps
// itself behaves as ASP.NET says.
internal sealed class ChallengeResultHandler(IAuthorizationMiddlewareResultHandler inner) : IAuthorizationMiddlewareResultHandler
{
	public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
	{
		await inner.HandleAsync(next, context, policy, authorizeResult).ConfigureAwait(false);
		if (!authorizeResult.Succeeded)
			await Challenges.Adapt(context, authorizeResult.Forbidden).ConfigureAwait(false);
	}
}

internal static class Challenges
{
	/// <summary>Turns what the scheme answered into something this client can act on.</summary>
	public static Task Adapt(HttpContext context, bool forbidden)
	{
		var response = context.Response;
		if (response.HasStarted || context.GetEndpoint() is not { } endpoint || endpoint.Metadata.GetMetadata<ModuleEndpoint>() is null)
			return Task.CompletedTask;
		// .NET's own way of saying this endpoint is one a browser goes to
		if (endpoint.Metadata.GetMetadata<IAllowCookieRedirectMetadata>() is not null)
			return Task.CompletedTask;

		var location = response.Headers.Location.ToString();
		var redirect = response.StatusCode is >= 300 and < 400 && location.Length > 0;
		var status = forbidden ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
		var title = forbidden ? "You may not do that." : "Sign in first.";
		var representation = Negotiation.Pick(context.Request, context.RequestServices.GetServices<IRepresentation>());

		if (representation is not { HandlesForms: true })
		{
			// Location stays, for a client that can do something with it. A bearer scheme answers 401 with an empty body.
			var bare = response.StatusCode == status && response.ContentType is null && response.ContentLength is null or 0;
			return redirect || bare ? Problems.WriteAsync(context, Problems.Of(status, title)) : Task.CompletedTask;
		}

		if (redirect && context.Request.Headers.ContainsKey("HX-Request"))
		{
			// htmx would follow the redirect and put the sign-in page where the fragment goes
			_ = response.Headers.Remove("Location");
			response.Headers["HX-Redirect"] = location;
			response.StatusCode = status;
			return Task.CompletedTask;
		}

		return forbidden && response.StatusCode == StatusCodes.Status403Forbidden && response.ContentType is null
			? representation.WriteAsync(context, new Reply<object>.Failed(Problems.Of(status, title)))
			: Task.CompletedTask;
	}
}
