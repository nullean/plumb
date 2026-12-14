using System.Security.Claims;

namespace Nullean.Plumb.Auth;

/// <summary>The claims a signed-in user has whoever signed them in, so a policy does not care which provider it was.</summary>
public static class SignInClaims
{
	/// <summary>What <c>User.Identity.Name</c> reads.</summary>
	public const string Name = "name";

	/// <summary>What <c>User.IsInRole</c> and <c>RequireRole</c> read.</summary>
	public const string Role = "role";

	/// <summary>The provider's own id for the user.</summary>
	public const string Subject = "sub";

	public const string Email = "email";

	// where a name is looked for when the provider sent none
	private static readonly string[] Names = [ClaimTypes.Name, "preferred_username", Email, ClaimTypes.Email, Subject, ClaimTypes.NameIdentifier];

	internal static ClaimsIdentity Normalize(ClaimsIdentity source)
	{
		var identity = new ClaimsIdentity(source.Claims, source.AuthenticationType, Name, Role);
		if (identity.FindFirst(Name) is null && Names.Select(source.FindFirst).FirstOrDefault(c => c is not null) is { } named)
			identity.AddClaim(new Claim(Name, named.Value));
		// Entra calls them "roles"; an app signing in on its own uses the long name
		foreach (var role in source.Claims.Where(c => c.Type is "roles" or ClaimTypes.Role).ToArray())
		{
			if (!identity.HasClaim(Role, role.Value))
				identity.AddClaim(new Claim(Role, role.Value));
		}
		return identity;
	}
}
