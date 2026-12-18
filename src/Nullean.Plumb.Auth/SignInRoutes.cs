using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Auth;

public static class SignInRoutes
{
	internal const string Login = "/login";
	internal const string Logout = "/logout";
	internal const string Denied = "/login/denied";
	internal const string Failed = "/login/failed";

	/// <summary>
	/// <c>GET /login?returnUrl=</c> goes to the provider, or asks which when there are several. <c>POST /logout</c> ends the session and needs the
	/// anti-forgery token, which <see cref="SignOutButton"/> writes.
	/// </summary>
	public static IEndpointRouteBuilder MapSignIn(this IEndpointRouteBuilder app)
	{
		ArgumentNullException.ThrowIfNull(app);
		// these have to answer whatever the app requires of everything else
		_ = app.MapGet(Login, SignIn).AllowAnonymous();
		_ = app.MapPost(Logout, SignOut).AllowAnonymous();
		_ = app.MapGet(Denied, context => Say(context, "You may not do that.", StatusCodes.Status403Forbidden)).AllowAnonymous();
		_ = app.MapGet(Failed, context => Say(context, "Signing in did not work.", StatusCodes.Status400BadRequest)).AllowAnonymous();
		if (app.ServiceProvider.GetService<AccountOptions>() is { } accounts)
			Accounts.Map(app, accounts);
		return app;
	}

	/// <summary>A button that signs the user out, for a layout: <c>@HttpContext.SignOutButton()</c>.</summary>
	public static IHtmlContent SignOutButton(this HttpContext context, string text = "Sign out", string css = "btn")
	{
		ArgumentNullException.ThrowIfNull(context);
		var csrf = CsrfToken.For(context);
		return new HtmlString(
			$"<form class=\"inline\" method=\"post\" action=\"{Encode(context.Request.PathBase + Logout)}\">" +
				$"<input type=\"hidden\" name=\"{Encode(csrf.FieldName)}\" value=\"{Encode(csrf.Value)}\">" +
				$"<button class=\"{Encode(css)}\" type=\"submit\">{Encode(text)}</button></form>"
		);
	}

	private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

	private static async Task SignIn(HttpContext context)
	{
		var back = Local(context, context.Request.Query["returnUrl"].ToString());
		var providers = (await context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync().ConfigureAwait(false)).Where(
			s => !string.IsNullOrEmpty(s.DisplayName)
		).ToArray();
		var local = context.RequestServices.GetService<AccountOptions>() is not null;
		if (providers.Length == 0 && !local)
			throw new InvalidOperationException("Nothing to sign in with: add a provider in AddAuth, such as auth.GitHub(…).");

		var asked = context.Request.Query["provider"].ToString();
		var chosen = providers.Length == 1 && !local ? providers[0] : providers.FirstOrDefault(s => s.Name == asked);
		if (chosen is not null)
		{
			// htmx (a boosted link too) would follow the redirect to the provider inside its own request, which the browser blocks
			if (context.Request.Headers.ContainsKey("HX-Request"))
			{
				context.Response.Headers["HX-Redirect"] = (context.Request.PathBase + context.Request.Path + context.Request.QueryString).ToString();
				return;
			}
			await context.ChallengeAsync(chosen.Name, new AuthenticationProperties { RedirectUri = back }).ConfigureAwait(false);
			return;
		}

		var page = new HtmlContentBuilder().AppendHtml("<main id=\"main\"><h1>Sign in</h1>");
		if (local)
			_ = page.AppendHtml(Accounts.LoginForm(context, back, null));
		foreach (var provider in providers)
		{
			var link = context.Request.PathBase + Login + QueryString.Create(new KeyValuePair<string, string?>[]
			{
				new("provider", provider.Name),
				new("returnUrl", back)
			}).ToUriComponent();
			_ = page.AppendHtml($"<p><a class=\"btn\" href=\"{Encode(link)}\">Continue with {Encode(provider.DisplayName!)}</a></p>");
		}
		await context.WriteHtmlPageAsync("Sign in", page.AppendHtml("</main>")).ConfigureAwait(false);
	}

	private static async Task SignOut(HttpContext context)
	{
		if (!await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context).ConfigureAwait(false))
		{
			await Say(context, "That form was invalid or has expired.", StatusCodes.Status400BadRequest).ConfigureAwait(false);
			return;
		}
		await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
		if (context.RequestServices.GetService<SignOutHeaders>() is { } headers)
			context.Response.Headers["Clear-Site-Data"] = headers.ClearSiteData;
		context.Response.StatusCode = StatusCodes.Status303SeeOther;
		context.Response.Headers.Location = Local(context, context.Request.Query["returnUrl"].ToString());
	}

	/// <summary>Only a path of this app: anything a browser would read as another site is the app's root.</summary>
	internal static string LocalUrl(HttpContext context, string url) => Local(context, url);

	private static string Local(HttpContext context, string url) =>
		url.Length > 0 && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) && !url.Any(char.IsControl)
			? url
			: context.Request.PathBase + "/";

	private static Task Say(HttpContext context, string title, int status) =>
		context.WriteHtmlPageAsync(
			title,
			new HtmlString($"<main id=\"main\"><h1>{Encode(title)}</h1><p><a href=\"{Encode(context.Request.PathBase + "/")}\">Back</a></p></main>"),
			status
		);
}
