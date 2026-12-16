using Microsoft.AspNetCore.Authorization;

namespace Nullean.Plumb.Auth;

/// <summary>Policies for APIs: a role, a claim, a scope.</summary>
public static class AuthorizationPolicies
{
	/// <summary>A policy that needs a signed-in user with any of <paramref name="roles"/> (the <c>role</c> claim).</summary>
	public static AuthorizationOptions AddRolePolicy(this AuthorizationOptions options, string name, params string[] roles)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.AddPolicy(name, p => p.RequireAuthenticatedUser().RequireRole(roles));
		return options;
	}

	/// <summary>A policy that needs a signed-in user with the claim <paramref name="type"/>, with any of <paramref name="values"/> when given.</summary>
	public static AuthorizationOptions AddClaimPolicy(this AuthorizationOptions options, string name, string type, params string[] values)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.AddPolicy(name, p => p.RequireAuthenticatedUser().RequireClaim(type, values));
		return options;
	}

	/// <summary>
	/// Needs every one of <paramref name="scopes"/>, read from <c>scope</c> (a space separated list, or one claim for each) or
	/// <c>scp</c>, the claims OAuth servers use.
	/// </summary>
	public static AuthorizationPolicyBuilder RequireScope(this AuthorizationPolicyBuilder policy, params string[] scopes)
	{
		ArgumentNullException.ThrowIfNull(policy);
		return policy.RequireAssertion(context =>
		{
			var granted = context
				.User
				.Claims
				.Where(c => c.Type is "scope" or "scp")
				.SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
				.ToHashSet(StringComparer.Ordinal);
			return scopes.All(granted.Contains);
		});
	}
}
