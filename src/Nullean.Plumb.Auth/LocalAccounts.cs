using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Auth;

/// <summary>What <see cref="LocalAccountsRegistration.LocalAccounts"/> is told.</summary>
public sealed class AccountOptions
{
	internal bool UseMemory;

	/// <summary>
	/// The address of the app as a visitor types it (<c>https://example.com</c>), which the links in mail start with. It is said rather than read from the request
	/// because a request's <c>Host</c> is whatever the sender wrote: with it, anyone could have a reset link for your user pointed at their own site.
	/// </summary>
	public string? BaseUrl { get; set; }

	/// <summary>The fewest characters of a password. Length is what makes one strong; no mix of characters is asked for.</summary>
	public int MinPasswordLength { get; set; } = 10;

	/// <summary>The most characters of a password, so that hashing one is not a way to tie the server up.</summary>
	public int MaxPasswordLength { get; set; } = 128;

	/// <summary>Wrong passwords in a row that lock the account for <see cref="LockoutFor"/>.</summary>
	public int MaxFailedAttempts { get; set; } = 5;

	public TimeSpan LockoutFor { get; set; } = TimeSpan.FromMinutes(15);

	public TimeSpan ConfirmationLifetime { get; set; } = TimeSpan.FromDays(2);

	public TimeSpan ResetLifetime { get; set; } = TimeSpan.FromHours(1);

	/// <summary>False when accounts are made some other way (an invitation, an admin): <c>/register</c> is not mapped.</summary>
	public bool AllowRegistration { get; set; } = true;

	/// <summary>
	/// The most posts to the account routes (sign-in, sign-up, forgot, reset, change) from one address in <see cref="RateWindow"/>, then a <c>429</c> with
	/// <c>Retry-After</c>. Without it a script can try one password on many accounts, which a lockout of each account does not see. Zero turns it off. The address is
	/// the connection's: behind a proxy, call <c>UseForwardedHeaders</c> so that it is the visitor's and not the proxy's.
	/// </summary>
	public int MaxRequestsPerAddress { get; set; } = 20;

	public TimeSpan RateWindow { get; set; } = TimeSpan.FromMinutes(1);

	/// <summary>The most reset links mailed to one mailbox in an hour, however many ask: the rest are answered the same and not sent. Zero turns it off.</summary>
	public int MaxResetMailsPerHour { get; set; } = 3;

	/// <summary>The rounds of PBKDF2. Lower it for tests only, and never below 1,000.</summary>
	public int HashRounds { get; set; } = PasswordHasher.DefaultRounds;

	/// <summary>Keeps accounts in memory (<see cref="InMemoryAccountStore"/>): for development and tests.</summary>
	public AccountOptions InMemory()
	{
		UseMemory = true;
		return this;
	}
}

public static class LocalAccountsRegistration
{
	/// <summary>
	/// Accounts of the app's own: sign-up with a confirmation mailed to the address, sign-in with a password, a forgotten password and a changed one,
	/// lockout after wrong passwords, and sessions that end when the password changes. <c>app.MapSignIn()</c> maps <c>/register</c>, <c>/confirm</c>, <c>/forgot</c>,
	/// <c>/reset</c>, <c>/password</c> and a password form on <c>/login</c>. It needs <c>AddMail</c> for the links, an <see cref="IAccountStore"/> (or
	/// <c>o.InMemory()</c>) and <see cref="AccountOptions.BaseUrl"/>; the app does not start without them.
	/// </summary>
	/// <remarks>
	/// Posts are limited by address and reset mails by mailbox (see <see cref="AccountOptions.MaxRequestsPerAddress"/>). What it does not do, and the app has to:
	/// second factors, and keep the data-protection keys where every instance can read them, since the links are protected with them.
	/// </remarks>
	public static AuthBuilder LocalAccounts(this AuthBuilder auth, Action<AccountOptions> configure)
	{
		ArgumentNullException.ThrowIfNull(auth);
		var options = new AccountOptions();
		configure(options);
		var services = auth.Authentication.Services;
		_ = services.AddSingleton(options);
		_ = services.AddDataProtection();
		if (options.UseMemory)
			services.TryAddSingleton<IAccountStore, InMemoryAccountStore>();
		_ = services.AddSingleton<AccountTokens>();
		_ = services.AddSingleton<AttemptLimiter>();
		// a session of a password that has since changed is not one: what a user does after a reset to throw out whoever had it
		_ = services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o =>
		{
			var previous = o.Events.OnValidatePrincipal;
			o.Events.OnValidatePrincipal = async context =>
			{
				if (context.Principal?.FindFirst(Accounts.StampClaim) is { } stamp && context.Principal.FindFirst(SignInClaims.Subject) is { } id)
				{
					var account = await context
						.HttpContext
						.RequestServices
						.GetRequiredService<IAccountStore>()
						.FindByIdAsync(id.Value, context.HttpContext.RequestAborted)
						.ConfigureAwait(false);
					if (account is null || account.SecurityStamp != stamp.Value)
					{
						context.RejectPrincipal();
						await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
						return;
					}
				}
				await previous(context).ConfigureAwait(false);
			};
		});
		return auth;
	}
}

internal static class Accounts
{
	public const string StampClaim = "plumb:stamp";
	private const string Register = "/register";
	private const string Confirm = "/confirm";
	private const string Forgot = "/forgot";
	private const string Reset = "/reset";
	private const string Password = "/password";
	private const string Wrong = "That email and password do not go together, or the address is not confirmed yet.";

	// a hash to spend the time of one on when there is no account, so that a sign-in does not say whether there is
	private static readonly string Decoy = PasswordHasher.Hash("a password nobody has", 1_000);

	public static void Map(IEndpointRouteBuilder app, AccountOptions options)
	{
		var services = app.ServiceProvider;
		if (
			options.BaseUrl is not { Length: > 0 } || !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUrl) ||
			baseUrl.Scheme is not ("http" or "https")
		)
			throw new InvalidOperationException(
				"LocalAccounts needs AccountOptions.BaseUrl, the address of the app as a visitor types it: it is what the links in mail start with."
			);
		if (options.HashRounds < 1_000)
			throw new InvalidOperationException("AccountOptions.HashRounds is at least 1,000 (and 600,000 outside tests).");
		if (services.GetService<IAccountStore>() is null)
			throw new InvalidOperationException("LocalAccounts needs somewhere to keep accounts: an IAccountStore in the services, or o.InMemory().");
		if (services.GetService<IMailOutbox>() is null)
			throw new InvalidOperationException("LocalAccounts sends links by mail: call AddMail on the builder.");

		_ = app.MapPost(SignInRoutes.Login + "/password", Limited(options, context => SignIn(context, options))).AllowAnonymous();
		if (options.AllowRegistration)
		{
			_ = app.MapGet(
				Register,
				context => Form(
					context,
					"Create an account",
					Register,
					[("email", "Email", "email"), ("password", "Password", "password")],
					"Create account",
					null,
					null
				)
			).AllowAnonymous();
			_ = app.MapPost(Register, Limited(options, context => Registering(context, options))).AllowAnonymous();
		}
		_ = app.MapGet(Confirm, context => TokenForm(context, "Confirm your address", Confirm, "Confirm", [])).AllowAnonymous();
		_ = app.MapPost(Confirm, Limited(options, Confirming)).AllowAnonymous();
		_ = app.MapGet(
			Forgot,
			context => Form(context, "Forgot your password", Forgot, [("email", "Email", "email")], "Send a link", null, null)
		).AllowAnonymous();
		_ = app.MapPost(Forgot, Limited(options, context => Forgetting(context, options))).AllowAnonymous();
		_ = app.MapGet(
			Reset,
			context => TokenForm(context, "Choose a new password", Reset, "Change password", [("password", "New password", "password")])
		).AllowAnonymous();
		_ = app.MapPost(Reset, Limited(options, context => Resetting(context, options))).AllowAnonymous();
		_ = app.MapPost(Password, Limited(options, context => Changing(context, options))).RequireAuthorization();
	}

	// too many posts from one address is a 429 before anything is read or hashed
	private static RequestDelegate Limited(AccountOptions options, RequestDelegate next) =>
		async context =>
		{
			if (options.MaxRequestsPerAddress > 0)
			{
				var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
				var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
				if (
					!context
						.RequestServices
						.GetRequiredService<AttemptLimiter>()
						.Allow("address:" + address, options.MaxRequestsPerAddress, options.RateWindow, now, out var wait)
				)
				{
					context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
					context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(
						System.Globalization.CultureInfo.InvariantCulture
					);
					return;
				}
			}
			await next(context).ConfigureAwait(false);
		};

	// ---- the sign-in form, on the page /login shows

	public static IHtmlContent LoginForm(HttpContext context, string back, string? message, string email = "")
	{
		var csrf = CsrfToken.For(context);
		var action = context.Request.PathBase + SignInRoutes.Login + "/password";
		var register = context.RequestServices.GetService<AccountOptions>() is { AllowRegistration: true }
			? $" <a href=\"{Encode(context.Request.PathBase + Register)}\">Create an account</a>"
			: "";
		return new HtmlString(
			$"<form method=\"post\" action=\"{Encode(action)}\">{Hidden(csrf)}<input type=\"hidden\" name=\"returnUrl\" value=\"{Encode(back)}\">" +
				(message is null ? "" : $"<p class=\"field-error\" role=\"alert\">{Encode(message)}</p>") +
				$"<p><label for=\"email\">Email</label><input id=\"email\" name=\"email\" type=\"email\" autocomplete=\"username\" required value=\"{Encode(email)}\"></p>" +
				"<p><label for=\"password\">Password</label><input id=\"password\" name=\"password\" type=\"password\" autocomplete=\"current-password\" required></p>" +
				$"<p><button class=\"btn\" type=\"submit\">Sign in</button> <a href=\"{Encode(context.Request.PathBase + Forgot)}\">Forgot your password?</a>{register}</p></form>"
		);
	}

	private static async Task SignIn(HttpContext context, AccountOptions options)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		var email = Normalize(form["email"]);
		var password = form["password"].ToString();
		var back = SignInRoutes.LocalUrl(context, form["returnUrl"].ToString());
		var store = context.RequestServices.GetRequiredService<IAccountStore>();
		var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

		var account = email is null || password.Length > options.MaxPasswordLength
			? null
			: await store.FindByEmailAsync(email, context.RequestAborted).ConfigureAwait(false);
		// whether there is an account, whether it is locked and whether it is confirmed all cost the same and answer the same
		var right = PasswordHasher.Verify(password, account?.PasswordHash ?? Decoy);
		if (account is null || account.LockedUntil > now || !right)
		{
			if (account is { } known && !(known.LockedUntil > now))
			{
				var failed = known.FailedAttempts + 1;
				await store.UpdateAsync(
					known with
					{
						FailedAttempts = failed >= options.MaxFailedAttempts ? 0 : failed,
						LockedUntil = failed >= options.MaxFailedAttempts ? now + options.LockoutFor : null
					},
					context.RequestAborted
				).ConfigureAwait(false);
			}
			await context.WriteHtmlPageAsync(
				"Sign in",
				new HtmlContentBuilder()
					.AppendHtml("<main id=\"main\"><h1>Sign in</h1>")
					.AppendHtml(LoginForm(context, back, Wrong, email ?? ""))
					.AppendHtml("</main>"),
				StatusCodes.Status401Unauthorized
			).ConfigureAwait(false);
			return;
		}
		if (!account.EmailConfirmed)
		{
			await context.WriteHtmlPageAsync(
				"Sign in",
				new HtmlContentBuilder()
					.AppendHtml("<main id=\"main\"><h1>Sign in</h1>")
					.AppendHtml(LoginForm(context, back, Wrong, email ?? ""))
					.AppendHtml("</main>"),
				StatusCodes.Status401Unauthorized
			).ConfigureAwait(false);
			return;
		}
		var update = account with { FailedAttempts = 0, LockedUntil = null };
		if (PasswordHasher.NeedsRehash(account.PasswordHash, options.HashRounds))
			update = update with { PasswordHash = PasswordHasher.Hash(password, options.HashRounds) };
		if (update != account)
			await store.UpdateAsync(update, context.RequestAborted).ConfigureAwait(false);
		await SignedIn(context, update).ConfigureAwait(false);
		context.Response.StatusCode = StatusCodes.Status303SeeOther;
		context.Response.Headers.Location = back;
	}

	private static Task SignedIn(HttpContext context, Account account) =>
		context.SignInAsync(
			CookieAuthenticationDefaults.AuthenticationScheme,
			new ClaimsPrincipal(
				new ClaimsIdentity(
					[
						new Claim(SignInClaims.Subject, account.Id),
						new Claim(SignInClaims.Email, account.Email),
						new Claim(SignInClaims.Name, account.Email),
						new Claim(StampClaim, account.SecurityStamp)
					],
					CookieAuthenticationDefaults.AuthenticationScheme
				)
			)
		);

	// ---- sign-up and confirmation

	private static async Task Registering(HttpContext context, AccountOptions options)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		var email = Normalize(form["email"]);
		var password = form["password"].ToString();
		var problem = email is null ? "That is not an email address." : PasswordProblem(password, email, options);
		if (problem is not null)
		{
			await Form(
				context,
				"Create an account",
				Register,
				[("email", "Email", "email"), ("password", "Password", "password")],
				"Create account",
				problem,
				email,
				StatusCodes.Status422UnprocessableEntity
			).ConfigureAwait(false);
			return;
		}
		var store = context.RequestServices.GetRequiredService<IAccountStore>();
		// hashed first either way, so that taking a little longer does not say the address is taken
		var account = new Account(Guid.CreateVersion7().ToString("N"), email!, PasswordHasher.Hash(password, options.HashRounds), false, NewStamp());
		if (await store.CreateAsync(account, context.RequestAborted).ConfigureAwait(false))
			Mail(
				context,
				account,
				"Confirm your address",
				$"Follow this link to confirm your address:\n\n{Link(options, Confirm, account, "confirm", options.ConfirmationLifetime, context)}\n\nIf you did not ask for this, ignore it."
			);
		// the same page whether the address was new or not
		await Say(context, "Check your email", "If that address can have an account, a link to confirm it is on its way.").ConfigureAwait(false);
	}

	private static async Task Confirming(HttpContext context)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		if (await Open(context, "confirm", form["token"].ToString()).ConfigureAwait(false) is not { } account)
		{
			await Say(context, "That link does not work", "It has expired or been used. Ask for a new one.", StatusCodes.Status400BadRequest).ConfigureAwait(
				false
			);
			return;
		}
		await context
			.RequestServices
			.GetRequiredService<IAccountStore>()
			.UpdateAsync(account with { EmailConfirmed = true, SecurityStamp = NewStamp() }, context.RequestAborted)
			.ConfigureAwait(false);
		await Say(context, "Address confirmed", "You can sign in now.").ConfigureAwait(false);
	}

	// ---- a forgotten password

	private static async Task Forgetting(HttpContext context, AccountOptions options)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		if (
			Normalize(form["email"]) is { } email &&
			await context
				.RequestServices
				.GetRequiredService<IAccountStore>()
				.FindByEmailAsync(email, context.RequestAborted)
				.ConfigureAwait(false) is { } account && MayMail(context, options, account)
		)
			Mail(
				context,
				account,
				"Choose a new password",
				$"Follow this link to choose a new password:\n\n{Link(options, Reset, account, "reset", options.ResetLifetime, context)}\n\nIf you did not ask for this, ignore it: nothing has changed."
			);
		await Say(context, "Check your email", "If there is an account with that address, a link is on its way.").ConfigureAwait(false);
	}

	private static async Task Resetting(HttpContext context, AccountOptions options)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		var token = form["token"].ToString();
		if (await Open(context, "reset", token).ConfigureAwait(false) is not { } account)
		{
			await Say(context, "That link does not work", "It has expired or been used. Ask for a new one.", StatusCodes.Status400BadRequest).ConfigureAwait(
				false
			);
			return;
		}
		var password = form["password"].ToString();
		if (PasswordProblem(password, account.Email, options) is { } problem)
		{
			await TokenForm(
				context,
				"Choose a new password",
				Reset,
				"Change password",
				[("password", "New password", "password")],
				problem,
				token,
				StatusCodes.Status422UnprocessableEntity
			).ConfigureAwait(false);
			return;
		}
		// the link came to the address, which is as good as confirming it; a new stamp ends the sessions of whoever had the old password
		await context
			.RequestServices
			.GetRequiredService<IAccountStore>()
			.UpdateAsync(
				account with
				{
					PasswordHash = PasswordHasher.Hash(password, options.HashRounds),
					EmailConfirmed = true,
					SecurityStamp = NewStamp(),
					FailedAttempts = 0,
					LockedUntil = null
				},
				context.RequestAborted
			)
			.ConfigureAwait(false);
		await Say(context, "Password changed", "You can sign in with it now.").ConfigureAwait(false);
	}

	// ---- a password the user changes

	private static async Task Changing(HttpContext context, AccountOptions options)
	{
		if (!await Valid(context).ConfigureAwait(false))
			return;
		var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
		var store = context.RequestServices.GetRequiredService<IAccountStore>();
		var account = context.User.FindFirst(SignInClaims.Subject) is { } id
			? await store.FindByIdAsync(id.Value, context.RequestAborted).ConfigureAwait(false)
			: null;
		var current = form["current"].ToString();
		if (account is null || current.Length > options.MaxPasswordLength || !PasswordHasher.Verify(current, account.PasswordHash))
		{
			await Say(
				context,
				"That is not your password",
				"Your current password was wrong. Nothing has changed.",
				StatusCodes.Status400BadRequest
			).ConfigureAwait(false);
			return;
		}
		var password = form["password"].ToString();
		if (PasswordProblem(password, account.Email, options) is { } problem)
		{
			await Say(context, "That password will not do", problem, StatusCodes.Status422UnprocessableEntity).ConfigureAwait(false);
			return;
		}
		var changed = account with
		{
			PasswordHash = PasswordHasher.Hash(password, options.HashRounds),
			SecurityStamp = NewStamp(),
			FailedAttempts = 0,
			LockedUntil = null
		};
		await store.UpdateAsync(changed, context.RequestAborted).ConfigureAwait(false);
		// this session goes on; every other one, and every link sent before, is over
		await SignedIn(context, changed).ConfigureAwait(false);
		await Say(context, "Password changed", "Other places you were signed in have been signed out.").ConfigureAwait(false);
	}

	// ---- the pieces

	private static string? PasswordProblem(string password, string email, AccountOptions options) =>
		password.Length < options.MinPasswordLength
			? $"A password is at least {options.MinPasswordLength} characters."
			: password.Length > options.MaxPasswordLength
				? $"A password is at most {options.MaxPasswordLength} characters."
				: string.Equals(password, email, StringComparison.OrdinalIgnoreCase) ? "A password is not your email address." : null;

	private static string? Normalize(string? email) =>
		email?.Trim() is { Length: > 0 and <= 254 } trimmed && MailAddress.TryCreate(trimmed, out var address) && address.Address == trimmed
			? trimmed.ToLowerInvariant()
			: null;

	private static string NewStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

	private static string Link(AccountOptions options, string path, Account account, string purpose, TimeSpan lifetime, HttpContext context) =>
		$"{options.BaseUrl!.TrimEnd('/')}{path}?token={Uri.EscapeDataString(context.RequestServices.GetRequiredService<AccountTokens>().Make(purpose, account, lifetime))}";

	// a mailbox that has had its share this hour gets no more, and is not told: what the page says is the same
	private static bool MayMail(HttpContext context, AccountOptions options, Account account)
	{
		if (options.MaxResetMailsPerHour <= 0)
			return true;
		var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
		return context
			.RequestServices
			.GetRequiredService<AttemptLimiter>()
			.Allow("mail:" + account.Email, options.MaxResetMailsPerHour, TimeSpan.FromHours(1), now, out _);
	}

	private static void Mail(HttpContext context, Account account, string subject, string text) =>
		context.RequestServices.GetRequiredService<IMailOutbox>().Send(new Mail(account.Email, subject, text));

	// the account a link was made for, if the link is ours, has not expired and no password or confirmation has changed the stamp since
	private static async Task<Account?> Open(HttpContext context, string purpose, string token)
	{
		if (context.RequestServices.GetRequiredService<AccountTokens>().Read(purpose, token) is not var (id, stamp))
			return null;
		var account = await context.RequestServices.GetRequiredService<IAccountStore>().FindByIdAsync(id, context.RequestAborted).ConfigureAwait(false);
		return account is not null && CryptographicOperations.FixedTimeEquals(
			System.Text.Encoding.UTF8.GetBytes(account.SecurityStamp),
			System.Text.Encoding.UTF8.GetBytes(stamp)
		) ? account : null;
	}

	private static async Task<bool> Valid(HttpContext context)
	{
		if (await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context).ConfigureAwait(false))
			return true;
		await Say(context, "That form was invalid or has expired", "Go back, reload the page and try again.", StatusCodes.Status400BadRequest).ConfigureAwait(
			false
		);
		return false;
	}

	private static Task Say(HttpContext context, string title, string text, int status = StatusCodes.Status200OK) =>
		context.WriteHtmlPageAsync(
			title,
			new HtmlString(
				$"<main id=\"main\"><h1>{Encode(title)}</h1><p>{Encode(text)}</p><p><a href=\"{Encode(context.Request.PathBase + SignInRoutes.Login)}\">Sign in</a></p></main>"
			),
			status
		);

	private static Task Form(
		HttpContext context,
		string title,
		string path,
		(string Name, string Label, string Type)[] fields,
		string button,
		string? message,
		string? email,
		int status = StatusCodes.Status200OK
	) => FormPage(context, title, path, fields, button, message, email, null, status);

	private static Task TokenForm(
		HttpContext context,
		string title,
		string path,
		string button,
		(string Name, string Label, string Type)[] fields,
		string? message = null,
		string? token = null,
		int status = StatusCodes.Status200OK
	) => FormPage(context, title, path, fields, button, message, null, token ?? context.Request.Query["token"].ToString(), status);

	private static Task FormPage(
		HttpContext context,
		string title,
		string path,
		(string Name, string Label, string Type)[] fields,
		string button,
		string? message,
		string? email,
		string? token,
		int status
	)
	{
		var csrf = CsrfToken.For(context);
		var body = new System.Text.StringBuilder(
			$"<main id=\"main\"><h1>{Encode(title)}</h1><form method=\"post\" action=\"{Encode(context.Request.PathBase + path)}\">{Hidden(csrf)}"
		);
		if (token is not null)
			_ = body.Append(Text($"<input type=\"hidden\" name=\"token\" value=\"{Encode(token)}\">"));
		if (message is not null)
			_ = body.Append(Text($"<p class=\"field-error\" role=\"alert\">{Encode(message)}</p>"));
		foreach (var (name, label, type) in fields)
		{
			var autocomplete = type == "password" ? "new-password" : "email";
			var value = name == "email" ? Encode(email ?? "") : "";
			_ = body.Append(
				Text(
					$"<p><label for=\"{name}\">{Encode(label)}</label><input id=\"{name}\" name=\"{name}\" type=\"{type}\" autocomplete=\"{autocomplete}\" required value=\"{value}\"></p>"
				)
			);
		}
		_ = body.Append(Text($"<p><button class=\"btn\" type=\"submit\">{Encode(button)}</button></p></form></main>"));
		return context.WriteHtmlPageAsync(title, new HtmlString(body.ToString()), status);
	}

	// a string the compiler does not hand to StringBuilder's culture-sensitive interpolation
	private static string Text(string html) => html;

	private static string Hidden(CsrfToken csrf) => $"<input type=\"hidden\" name=\"{Encode(csrf.FieldName)}\" value=\"{Encode(csrf.Value)}\">";

	private static string Encode(string value) => HtmlEncoder.Default.Encode(value);
}
