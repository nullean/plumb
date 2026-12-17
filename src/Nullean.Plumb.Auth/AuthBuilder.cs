using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Nullean.Plumb.Auth;

/// <summary>What <c>AddAuth</c> configures.</summary>
public sealed class AuthBuilder
{
	internal AuthBuilder(AuthenticationBuilder authentication) => Authentication = authentication;

	/// <summary>
	/// For any other handler (<c>AddGoogle</c>, <c>AddJwtBearer</c>). A scheme with a display name is offered on the sign-in page.
	/// </summary>
	public AuthenticationBuilder Authentication { get; }

	internal List<Func<ClaimsIdentity, HttpContext, ValueTask>> Transforms { get; } = [];

	/// <summary>The session cookie: its name, how long it lasts.</summary>
	public AuthBuilder Cookie(Action<CookieAuthenticationOptions> configure)
	{
		_ = Authentication.Services.Configure(CookieAuthenticationDefaults.AuthenticationScheme, configure);
		return this;
	}

	/// <summary>
	/// The session cookie as <c>__Host-plumb</c>: <c>Secure</c> always, <c>HttpOnly</c>, <c>SameSite=Lax</c>, <c>Path=/</c> and no
	/// <c>Domain</c>, which is what makes a browser refuse to let another subdomain or an insecure page set or replace it. It needs HTTPS (a
	/// browser takes <c>localhost</c> as secure) and an app that is not under a <c>PathBase</c>.
	/// </summary>
	public AuthBuilder HostCookie() =>
		Cookie(o =>
		{
			o.Cookie.Name = "__Host-plumb";
			o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
			o.Cookie.HttpOnly = true;
			o.Cookie.SameSite = SameSiteMode.Lax;
			o.Cookie.Path = "/";
			o.Cookie.Domain = null;
		});

	/// <summary>
	/// Sends <c>Clear-Site-Data</c> when the user signs out, so the browser drops what the session left behind. Without arguments it asks
	/// for <c>"cache"</c>, <c>"cookies"</c> and <c>"storage"</c>; name others (<c>"cache"</c> alone, say) to ask for less. A browser honours it over HTTPS only.
	/// </summary>
	public AuthBuilder ClearSiteDataOnSignOut(params string[] directives)
	{
		var value = string.Join(", ", (directives.Length == 0 ? ["cache", "cookies", "storage"] : directives).Select(d => $"\"{d.Trim('"')}\""));
		_ = Authentication.Services.AddSingleton(new SignOutHeaders(value));
		return this;
	}

	/// <summary>Adds to or changes the user's claims as they sign in; what is here then is what every later request sees.</summary>
	public AuthBuilder Claims(Func<ClaimsIdentity, HttpContext, ValueTask> transform)
	{
		Transforms.Add(transform);
		return this;
	}

	/// <summary>
	/// API keys for callers that are not browsers: a header (<c>X-Api-Key</c> unless <see cref="ApiKeyOptions.Header"/> says otherwise)
	/// checked against <see cref="ApiKeyOptions.Keys"/> and an <see cref="IApiKeyStore"/> the app registers. A request that
	/// carries one is authenticated by it; any other is left to the cookie.
	/// </summary>
	public AuthBuilder ApiKey(Action<ApiKeyOptions>? configure = null)
	{
		Authentication.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ApiKeyOptions>, ApiKeyOptionsValidator>());
		_ = Authentication.Services.AddOptions<ApiKeyOptions>(ApiKeyDefaults.Scheme).ValidateOnStart();
		_ = Authentication.AddScheme<ApiKeyOptions, ApiKeyHandler>(
			ApiKeyDefaults.Scheme,
			null,
			configure ??
				(_ =>
				{ })
		);
		return this;
	}

	/// <summary>
	/// Any OpenID Connect provider (Entra, Auth0, Okta, Keycloak): give it an <c>Authority</c>, a <c>ClientId</c> and a <c>ClientSecret</c>, and
	/// register <c>/signin-{scheme}</c> there as the redirect URI.
	/// </summary>
	public AuthBuilder OpenIdConnect(string scheme, string displayName, Action<OpenIdConnectOptions> configure)
	{
		Stop<OpenIdConnectOptions>(scheme, o => StartupChecks.OpenIdConnect(scheme, o));
		_ = Authentication.AddOpenIdConnect(scheme, displayName, o =>
		{
			o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
			// each provider needs paths of its own, or the first one answers for all of them
			o.CallbackPath = $"/signin-{scheme}";
			o.SignedOutCallbackPath = $"/signout-callback-{scheme}";
			o.RemoteSignOutPath = $"/signout-{scheme}";
			o.ResponseType = "code";
			o.GetClaimsFromUserInfoEndpoint = true;
			o.MapInboundClaims = false;
			o.TokenValidationParameters.NameClaimType = SignInClaims.Name;
			o.TokenValidationParameters.RoleClaimType = SignInClaims.Role;
			o.Scope.Add("email");
			o.Events.OnRemoteFailure = Failed;
			configure(o);
		});
		return this;
	}

	/// <summary>
	/// Signs in with GitHub: give it the <c>ClientId</c> and <c>ClientSecret</c> of an OAuth app whose callback URL is <c>/signin-github</c>.
	/// The login is <c>preferred_username</c>; an email comes only when the user has made one public.
	/// </summary>
	public AuthBuilder GitHub(Action<OAuthOptions> configure)
	{
		Stop<OAuthOptions>("github", StartupChecks.GitHub);
		_ = Authentication.AddOAuth("github", "GitHub", o =>
		{
			o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
			o.CallbackPath = "/signin-github";
			o.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
			o.TokenEndpoint = "https://github.com/login/oauth/access_token";
			o.UserInformationEndpoint = "https://api.github.com/user";
			o.UsePkce = true;
			o.Scope.Add("read:user");
			o.ClaimActions.MapJsonKey(SignInClaims.Subject, "id");
			o.ClaimActions.MapJsonKey("preferred_username", "login");
			o.ClaimActions.MapJsonKey(SignInClaims.Name, "name");
			o.ClaimActions.MapJsonKey(SignInClaims.Email, "email");
			o.Events.OnCreatingTicket = ReadUser;
			o.Events.OnRemoteFailure = Failed;
			configure(o);
		});
		return this;
	}

	// The framework checks a handler's options when the first request makes one (and an app with a remote handler makes it for every request),
	// with a message that does not say which provider or where to set it. This is the same check at start, with the way to fix it. The check runs
	// as a post-configure, which comes before the framework's validation and after whatever the app configured, however it did.
	private void Stop<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions>(
		string scheme,
		Action<TOptions> check
	) where TOptions : class
	{
		var services = Authentication.Services;
		_ = services.PostConfigure(scheme, check);
		_ = services.AddOptions<TOptions>(scheme).ValidateOnStart();
	}

	private static async Task ReadUser(OAuthCreatingTicketContext context)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, context.Options.UserInformationEndpoint);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
		// GitHub refuses a request without one
		request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Nullean.Plumb.Auth", null));
		using var response = await context.Backchannel.SendAsync(request, context.HttpContext.RequestAborted).ConfigureAwait(false);
		_ = response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadAsStreamAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);
		using var user = await JsonDocument.ParseAsync(body, default, context.HttpContext.RequestAborted).ConfigureAwait(false);
		context.RunClaimActions(user.RootElement);
	}

	// the user said no at the provider, or the round trip went stale: a page rather than a 500
	private static Task Failed(RemoteFailureContext context)
	{
		context.Response.Redirect(context.Request.PathBase + SignInRoutes.Failed);
		context.HandleResponse();
		return Task.CompletedTask;
	}
}

internal sealed record SignOutHeaders(string ClearSiteData);
