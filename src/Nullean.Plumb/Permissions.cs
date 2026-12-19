using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

// what guards one operation: its When, and the authorization its endpoint ended up with
internal sealed class OperationGuard
{
	public Func<object, RequestContext, bool>? Allows;
	public string? Policy;
	public IReadOnlyList<IAuthorizeData> Authorize = [];
	public IReadOnlyList<AuthorizationPolicy> Policies = [];
}

/// <summary>What the request's user may do, so a page offers nothing its endpoint would refuse.</summary>
public static class Permissions
{
	/// <summary>
	/// The module's operations narrowed to what is allowed: by each endpoint's authorization and, for <paramref name="item"/>, its When.
	/// An endpoint's policies are evaluated without a resource; an operation's <c>Authorize</c> policy with the item.
	/// </summary>
	public static async ValueTask<ModuleOperations> For(HttpContext context, object? item)
	{
		var endpoint = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>();
		if (endpoint is null)
			return new ModuleOperations(false, false, false, [], []);
		var declared = endpoint.Operations;

		async ValueTask<bool> Allowed(string name)
		{
			if (!endpoint.Guards.TryGetValue(name, out var guard))
				return true;
			if (
				item is not null && guard.Policy is { } resourcePolicy &&
				!(await context
					.RequestServices
					.GetRequiredService<IAuthorizationService>()
					.AuthorizeAsync(context.User, item, resourcePolicy)
					.ConfigureAwait(false)).Succeeded
			)
				return false;
			if (item is not null && guard.Allows is { } allows && !allows(item, ModuleRequest.Of(context)))
				return false;
			if (guard.Authorize.Count == 0 && guard.Policies.Count == 0)
				return true;
			var policies = context.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
			var policy = await AuthorizationPolicy.CombineAsync(policies, guard.Authorize, guard.Policies).ConfigureAwait(false);
			return policy is null || (await context
				.RequestServices
				.GetRequiredService<IAuthorizationService>()
				.AuthorizeAsync(context.User, null, policy)
				.ConfigureAwait(false)).Succeeded;
		}

		async ValueTask<IReadOnlyList<string>> Narrow(IReadOnlyList<string> names)
		{
			var allowed = new List<string>(names.Count);
			foreach (var name in names)
			{
				if (await Allowed(name).ConfigureAwait(false))
					allowed.Add(name);
			}
			return allowed;
		}

		return new ModuleOperations(
			declared.Create && await Allowed(ModuleRequest.Create).ConfigureAwait(false),
			declared.Update && await Allowed(ModuleRequest.Update).ConfigureAwait(false),
			declared.Delete && await Allowed(ModuleRequest.Delete).ConfigureAwait(false),
			await Narrow(declared.ItemActions).ConfigureAwait(false),
			await Narrow(declared.CollectionActions).ConfigureAwait(false)
		)
		{
			BulkActions = await Narrow(declared.BulkActions).ConfigureAwait(false),
			Uploads = await Narrow(declared.Uploads).ConfigureAwait(false),
			// the rows are made by Create, so whoever may not create is not offered the form
			Import = declared.Import && declared.Create && await Allowed(ModuleRequest.Create).ConfigureAwait(false)
		};
	}
}

internal static class ModuleRequest
{
	// no action can be called these: they are how an operation is told apart from an action of the same name
	public const string Create = "+create";
	public const string Update = "+update";
	public const string Patch = "+patch";
	public const string Delete = "+delete";

	public static RequestContext Of(HttpContext context) =>
		new(context.User, context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System, context.RequestAborted)
		{
			Headers = context.Request.Headers,
			Cookies = context.Request.Cookies,
			ResponseHeaders = context.Response.Headers,
			ResponseCookies = context.Response.Cookies,
			Route = context.Request.RouteValues,
			Tenant = Tenancy.Of(context),
			Services = context.RequestServices
		};
}

// on an endpoint, so its authorization can be read once every convention has been applied
internal sealed record OperationName(string Name);
