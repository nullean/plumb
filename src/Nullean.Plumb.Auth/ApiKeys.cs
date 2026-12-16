using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Nullean.Plumb.Auth;

/// <summary>The scheme name <c>auth.ApiKey()</c> registers under.</summary>
public static class ApiKeyDefaults
{
	public const string Scheme = "ApiKey";
}

/// <summary>Who a key belongs to: the name and roles a request with it has.</summary>
public sealed record ApiKeyOwner(string Name)
{
	/// <summary>Read by <c>RequireRole</c> and <c>User.IsInRole</c>.</summary>
	public IReadOnlyList<string> Roles { get; init; } = [];

	/// <summary>Any other claims the request has: scopes, a tenant.</summary>
	public IReadOnlyList<Claim> Claims { get; init; } = [];
}

/// <summary>A key the app lists in its options.</summary>
public sealed record ApiKey(string Key, string Name)
{
	public IReadOnlyList<string> Roles { get; init; } = [];

	public IReadOnlyList<Claim> Claims { get; init; } = [];
}

/// <summary>
/// Looks a key up when the options do not list it: in a database, a vault. Register it as a service. Compare with
/// <see cref="ApiKeys.Matches"/> or look up a hash, and do not log the key.
/// </summary>
public interface IApiKeyStore
{
	/// <summary>The owner of <paramref name="key"/>, or <c>null</c> when it is not one.</summary>
	ValueTask<ApiKeyOwner?> Find(string key, CancellationToken cancellationToken);
}

public sealed class ApiKeyOptions : AuthenticationSchemeOptions
{
	/// <summary>The request header that carries the key.</summary>
	public string Header { get; set; } = "X-Api-Key";

	/// <summary>Keys the app knows up front. Others go to the <see cref="IApiKeyStore"/>, when there is one.</summary>
	public List<ApiKey> Keys { get; } = [];
}

public static class ApiKeys
{
	/// <summary>Whether two keys are equal, in a time that does not tell how much of one matched.</summary>
	public static bool Matches(string presented, string expected)
	{
		ArgumentNullException.ThrowIfNull(presented);
		ArgumentNullException.ThrowIfNull(expected);
		// hashed to one length, so that length does not leak either
		Span<byte> a = stackalloc byte[SHA256.HashSizeInBytes];
		Span<byte> b = stackalloc byte[SHA256.HashSizeInBytes];
		_ = SHA256.HashData(Encoding.UTF8.GetBytes(presented), a);
		_ = SHA256.HashData(Encoding.UTF8.GetBytes(expected), b);
		return CryptographicOperations.FixedTimeEquals(a, b);
	}
}

internal sealed class ApiKeyHandler(IOptionsMonitor<ApiKeyOptions> options, ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<ApiKeyOptions>(
	options,
	logger,
	encoder
)
{
	protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		if (!Request.Headers.TryGetValue(Options.Header, out var values) || values.Count != 1 || values[0] is not { Length: > 0 } key)
			return AuthenticateResult.NoResult();

		ApiKeyOwner? owner = null;
		// every key is compared, so the time does not tell which one was close
		foreach (var known in Options.Keys)
		{
			if (ApiKeys.Matches(key, known.Key) && owner is null)
				owner = new ApiKeyOwner(known.Name) { Roles = known.Roles, Claims = known.Claims };
		}
		if (owner is null && Context.RequestServices.GetService(typeof(IApiKeyStore)) is IApiKeyStore store)
			owner = await store.Find(key, Context.RequestAborted).ConfigureAwait(false);
		if (owner is null)
			return AuthenticateResult.Fail("The API key is not valid.");

		var identity = new ClaimsIdentity(Scheme.Name, SignInClaims.Name, SignInClaims.Role);
		identity.AddClaim(new Claim(SignInClaims.Name, owner.Name));
		identity.AddClaim(new Claim(SignInClaims.Subject, owner.Name));
		foreach (var role in owner.Roles)
			identity.AddClaim(new Claim(SignInClaims.Role, role));
		identity.AddClaims(owner.Claims);
		return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
	}

	protected override Task HandleChallengeAsync(AuthenticationProperties properties)
	{
		Response.Headers.Append("WWW-Authenticate", $"{Scheme.Name} header=\"{Options.Header}\"");
		return Write(StatusCodes.Status401Unauthorized, "Sign in first.");
	}

	protected override Task HandleForbiddenAsync(AuthenticationProperties properties) => Write(StatusCodes.Status403Forbidden, "You may not do that.");

	private Task Write(int status, string title)
	{
		Response.StatusCode = status;
		return Results.Problem(statusCode: status, title: title).ExecuteAsync(Context);
	}
}

internal static class CredentialSchemes
{
	// the scheme AddJwtBearer registers under unless the app names it otherwise
	private const string Bearer = "Bearer";

	public static string? Of(HttpContext context)
	{
		var request = context.Request;
		var schemes = context.RequestServices.GetService(typeof(IOptions<AuthenticationOptions>)) is IOptions<AuthenticationOptions> o ? o.Value.Schemes : [];
		if (
			schemes.Any(s => s.Name == ApiKeyDefaults.Scheme) &&
			context.RequestServices.GetService(typeof(IOptionsMonitor<ApiKeyOptions>)) is IOptionsMonitor<ApiKeyOptions> keys && request.Headers.ContainsKey(
				keys.Get(ApiKeyDefaults.Scheme).Header
			)
		)
			return ApiKeyDefaults.Scheme;
		return schemes.Any(s => s.Name == Bearer) && request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
			? Bearer
			: null;
	}
}
