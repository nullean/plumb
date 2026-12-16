using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nullean.Plumb.Auth;
using Nullean.Plumb.Proxy;

namespace Nullean.Plumb.Tests;

/// <summary>Callers that are not browsers: an API key or a JWT, over the same modules and policies.</summary>
public class ApiAuthTests
{
	private const string Key = "k-3f9a1c7e5b2d";
	private static readonly SymmetricSecurityKey Signing = new(Encoding.UTF8.GetBytes("a-signing-key-of-at-least-32-bytes!!"));

	private sealed class Messages : ILoggerProvider, ILogger
	{
		public List<string> Lines { get; } = [];

		public ILogger CreateLogger(string categoryName) => this;

		public void Dispose()
		{ }

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Add(formatter(state, exception) + exception);
	}

	private sealed class Vault : IApiKeyStore
	{
		public ValueTask<ApiKeyOwner?> Find(string key, CancellationToken cancellationToken) =>
			ValueTask.FromResult(ApiKeys.Matches(key, "from-the-store") ? new ApiKeyOwner("vaulted") { Roles = ["admin"] } : null);
	}

	private static async Task<WebApplication> Start(Messages? log = null, bool store = false, string header = "X-Api-Key")
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		if (log is not null)
			_ = builder.Logging.AddProvider(log);
		builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = TestJson.Default);
		builder.Services.AddSingleton<WidgetService>();
		builder.Services.AddSingleton<OrderStore>();
		builder.Services.AddSingleton<PaymentStore>();
		builder.Services.AddSingleton<IIdempotencyStore, MemoryIdempotency>();
		builder.Services.AddSingleton<BookStore>();
		builder.Services.AddSingleton<MemoStore>();
		builder.Services.AddSingleton<AssetStore>();
		builder.Services.AddSingleton<CallerStore>();
		builder.Services.AddSingleton<DiaryStore>();
		builder.Services.AddForwarding();
		builder.Services.AddSingleton(new Upstream());
		if (store)
			builder.Services.AddSingleton<IApiKeyStore, Vault>();
		builder
			.Services
			.AddModules()
			.AddJson()
			.AddHtml()
			.AddAuth(auth =>
			{
				_ = auth.ApiKey(o =>
				{
					o.Header = header;
					o.Keys.Add(new ApiKey(Key, "reader-bot") { Roles = ["reader"], Claims = [new Claim("scope", "notes:read notes:write")] });
					o.Keys.Add(new ApiKey("k-admin", "admin-bot") { Roles = ["admin"] });
				});
				_ = auth.Authentication.AddJwtBearer("Bearer", o =>
				{
					o.MapInboundClaims = false;
					o.TokenValidationParameters = new TokenValidationParameters
					{
						IssuerSigningKey = Signing,
						ValidIssuer = "https://issuer.test",
						ValidAudience = "plumb",
						NameClaimType = SignInClaims.Name,
						RoleClaimType = SignInClaims.Role,
					};
				});
			});
		builder.Services.AddAuthorization(o =>
		{
			_ = o.AddRolePolicy("admins", "admin");
			_ = o.AddClaimPolicy("tenant", "tenant", "acme");
			o.AddPolicy("writers", p => p.RequireAuthenticatedUser().RequireScope("notes:write"));
		});
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapGet("/whoami", (HttpContext c) => $"{c.User.Identity!.Name}").RequireAuthorization(p => p.RequireAuthenticatedUser());
		app.MapGet("/admin", () => "admin").RequireAuthorization(new AuthorizeAttribute("admins"));
		app.MapGet("/tenant", () => "acme").RequireAuthorization(new AuthorizeAttribute("tenant"));
		app.MapGet("/writers", () => "write").RequireAuthorization("writers");
		app.MapGet("/keys-only", () => "keys").RequireAuthorization(p => p.AddAuthenticationSchemes(ApiKeyDefaults.Scheme).RequireAuthenticatedUser());
		app.MapModules().RequireAuthorization(p => p.RequireAuthenticatedUser());
		await app.StartAsync();
		return app;
	}

	private static async Task<HttpResponseMessage> Get(WebApplication app, string path, string? header = null, string? value = null, string? bearer = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (header is not null)
			request.Headers.Add(header, value);
		if (bearer is not null)
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
		return await app.GetTestClient().SendAsync(request);
	}

	private static string Token(string? role = null, string? scope = null, string audience = "plumb")
	{
		var claims = new Dictionary<string, object> { [SignInClaims.Name] = "jwt-bot" };
		if (role is not null)
			claims[SignInClaims.Role] = role;
		if (scope is not null)
			claims["scope"] = scope;
		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = "https://issuer.test",
			Audience = audience,
			Claims = claims,
			Expires = DateTime.UtcNow.AddMinutes(5),
			SigningCredentials = new SigningCredentials(Signing, SecurityAlgorithms.HmacSha256),
		});
	}

	private static async Task ShouldBeProblem(HttpResponseMessage response, HttpStatusCode status)
	{
		response.StatusCode.Should().Be(status);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await response.Content.ReadAsStringAsync()).Should().Contain($"\"status\":{(int)status}");
	}

	[Test]
	public async Task A_key_signs_the_caller_in_for_a_module()
	{
		await using var app = await Start();

		using var response = await Get(app, "/memos/1", "X-Api-Key", Key);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task The_key_is_a_user_of_the_endpoint()
	{
		await using var app = await Start();

		using var response = await Get(app, "/whoami", "X-Api-Key", Key);

		(await response.Content.ReadAsStringAsync()).Should().Be("reader-bot");
	}

	[Test]
	[Arguments(null)]
	[Arguments("wrong")]
	[Arguments("")]
	public async Task A_missing_or_wrong_key_gets_the_problem_401(string? key)
	{
		await using var app = await Start();

		using var module = await Get(app, "/memos/1", "X-Api-Key", key);
		using var plain = await Get(app, "/whoami", "X-Api-Key", key);

		await ShouldBeProblem(module, HttpStatusCode.Unauthorized);
		if (key is null or "")
		{
			// no credentials at all is the cookie's to answer: a redirect for what the app maps itself
			plain.StatusCode.Should().Be(HttpStatusCode.Redirect);
			return;
		}
		await ShouldBeProblem(plain, HttpStatusCode.Unauthorized);
		module.Headers.WwwAuthenticate.ToString().Should().Contain("ApiKey");
	}

	[Test]
	public async Task A_route_for_keys_only_answers_the_problem_without_a_redirect()
	{
		await using var app = await Start();

		using var response = await Get(app, "/keys-only");

		await ShouldBeProblem(response, HttpStatusCode.Unauthorized);
		response.Headers.Location.Should().BeNull();
		response.Headers.WwwAuthenticate.ToString().Should().Contain("X-Api-Key");
	}

	[Test]
	public async Task A_browser_without_a_key_is_still_redirected()
	{
		await using var app = await Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/memos/1");
		request.Headers.Accept.ParseAdd("text/html");

		using var response = await app.GetTestClient().SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.Redirect);
	}

	[Test]
	public async Task A_role_policy_lets_the_role_in_and_tells_the_others_no()
	{
		await using var app = await Start();

		using var admin = await Get(app, "/admin", "X-Api-Key", "k-admin");
		using var reader = await Get(app, "/admin", "X-Api-Key", Key);

		admin.StatusCode.Should().Be(HttpStatusCode.OK);
		await ShouldBeProblem(reader, HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task A_claim_policy_reads_the_claims_of_the_key()
	{
		await using var app = await Start();

		using var response = await Get(app, "/tenant", "X-Api-Key", Key);

		await ShouldBeProblem(response, HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task A_scope_is_one_word_of_the_scope_claim()
	{
		await using var app = await Start();

		using var key = await Get(app, "/writers", "X-Api-Key", Key);
		using var bare = await Get(app, "/writers", "X-Api-Key", "k-admin");
		using var jwt = await Get(app, "/writers", bearer: Token(scope: "notes:read notes:write"));
		using var partial = await Get(app, "/writers", bearer: Token(scope: "notes:read"));

		(key.StatusCode, bare.StatusCode, jwt.StatusCode, partial.StatusCode).Should().Be(
			(HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.Forbidden)
		);
	}

	[Test]
	public async Task The_header_has_the_name_the_app_gives_it()
	{
		await using var app = await Start(header: "Authorization-Key");

		using var named = await Get(app, "/memos/1", "Authorization-Key", Key);
		using var default_ = await Get(app, "/memos/1", "X-Api-Key", Key);

		(named.StatusCode, default_.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Unauthorized));
	}

	[Test]
	public async Task A_store_finds_the_keys_the_options_do_not_list()
	{
		await using var app = await Start(store: true);

		using var vaulted = await Get(app, "/admin", "X-Api-Key", "from-the-store");
		using var listed = await Get(app, "/memos/1", "X-Api-Key", Key);
		using var unknown = await Get(app, "/memos/1", "X-Api-Key", "nobody");

		(vaulted.StatusCode, listed.StatusCode, unknown.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Unauthorized));
	}

	[Test]
	public async Task A_key_is_never_logged()
	{
		var log = new Messages();
		await using var app = await Start(log, store: true);

		using var wrong = await Get(app, "/memos/1", "X-Api-Key", "secret-wrong-key");
		using var right = await Get(app, "/memos/1", "X-Api-Key", Key);

		wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		right.StatusCode.Should().Be(HttpStatusCode.OK);
		log.Lines.Should().NotBeEmpty().And.NotContain(l => l.Contains("secret-wrong-key") || l.Contains(Key));
	}

	[Test]
	public void Keys_match_only_when_equal()
	{
		(ApiKeys.Matches("abc", "abc"), ApiKeys.Matches("abc", "abd"), ApiKeys.Matches("abc", "abcd"), ApiKeys.Matches("", "abc")).Should().Be(
			(true, false, false, false)
		);
	}

	[Test]
	public async Task A_jwt_works_beside_the_key_and_the_roles_it_carries_count()
	{
		await using var app = await Start();

		using var admin = await Get(app, "/admin", bearer: Token("admin"));
		using var reader = await Get(app, "/admin", bearer: Token("reader"));
		using var module = await Get(app, "/memos/1", bearer: Token());

		// what the app maps itself is answered as ASP.NET does: a bare 403
		(admin.StatusCode, module.StatusCode, reader.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden));
	}

	[Test]
	public async Task A_missing_or_bad_jwt_gets_the_problem_401_too()
	{
		await using var app = await Start();

		using var none = await Get(app, "/memos/1");
		using var bad = await Get(app, "/memos/1", bearer: Token(audience: "someone-else"));

		await ShouldBeProblem(none, HttpStatusCode.Unauthorized);
		await ShouldBeProblem(bad, HttpStatusCode.Unauthorized);
		bad.Headers.WwwAuthenticate.ToString().Should().Contain("Bearer");
	}
}
