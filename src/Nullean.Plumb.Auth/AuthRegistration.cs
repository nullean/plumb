using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Auth;

public static class AuthRegistration
{
	/// <summary>
	/// Signs users in with a cookie, through whichever providers <paramref name="configure"/> adds. <c>app.MapSignIn()</c> maps the routes.
	/// Authorization stays ASP.NET's: <c>RequireAuthorization</c>, policies and <c>Authorize</c>.
	/// </summary>
	public static PlumbBuilder AddAuth(this PlumbBuilder builder, Action<AuthBuilder> configure)
	{
		ArgumentNullException.ThrowIfNull(builder);
		ArgumentNullException.ThrowIfNull(configure);
		var services = builder.Services;
		var auth = services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme);
		_ = auth.AddCookie(o =>
		{
			o.LoginPath = SignInRoutes.Login;
			o.LogoutPath = SignInRoutes.Logout;
			o.AccessDeniedPath = SignInRoutes.Denied;
		});
		_ = services.AddAuthorization();
		_ = services.AddAntiforgery();

		var sign = new AuthBuilder(auth);
		configure(sign);

		// last, so it wraps whatever the app said about the cookie
		_ = services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o =>
		{
			// a caller with a key or a token is judged by that, so a policy needs no scheme named; anyone else is the cookie's
			var chosen = o.ForwardDefaultSelector;
			o.ForwardDefaultSelector = context => chosen?.Invoke(context) ?? CredentialSchemes.Of(context);
			var previous = o.Events.OnSigningIn;
			o.Events.OnSigningIn = async context =>
			{
				if (context.Principal?.Identities.FirstOrDefault() is { } signedIn)
				{
					var identity = SignInClaims.Normalize(signedIn);
					foreach (var transform in sign.Transforms)
						await transform(identity, context.HttpContext).ConfigureAwait(false);
					context.Principal = new ClaimsPrincipal(identity);
				}
				await previous(context).ConfigureAwait(false);
			};
		});
		return builder;
	}
}
