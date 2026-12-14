using System.Net;
using System.Security.Claims;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Proxy;

namespace Nullean.Plumb.Tests;

/// <summary>The modules behind cookie sign-in, which answers a challenge with a redirect.</summary>
public class ChallengeTests
{
	private static async Task<WebApplication> Start(Action<IServiceCollection>? configure = null)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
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
		builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
		configure?.Invoke(builder.Services);
		builder.Services.AddAuthorization();
		builder.Services.AddModules().AddJson().AddHtml();
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapGet("/sign-in", async (HttpContext context) =>
		{
			var identity = new ClaimsIdentity([new(ClaimTypes.Name, "ada")], CookieAuthenticationDefaults.AuthenticationScheme);
			await context.SignInAsync(new ClaimsPrincipal(identity));
		});
		app.MapGet("/plain", () => "plain").RequireAuthorization();
		app.MapModules().RequireAuthorization(
			p => p.RequireAuthenticatedUser().RequireAssertion(a => a.Resource is not HttpContext c || !c.Request.Headers.ContainsKey("X-Forbid"))
		);
		await app.StartAsync();
		return app;
	}

	private static async Task<HttpResponseMessage> Get(WebApplication app, string path, string accept, string? cookie = null, params string[] headers)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		if (cookie is not null)
			request.Headers.Add("Cookie", cookie);
		foreach (var header in headers)
			request.Headers.Add(header, "true");
		return await app.GetTestClient().SendAsync(request);
	}

	private static async Task<string> SignIn(WebApplication app)
	{
		using var response = await app.GetTestClient().GetAsync("/sign-in");
		return response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
	}

	[Test]
	[Arguments("/memos/1", "application/json")]
	[Arguments("/assets/events", "text/event-stream")]
	public async Task A_client_that_is_not_a_browser_is_told_to_sign_in_rather_than_redirected(string path, string accept)
	{
		await using var app = await Start();

		using var response = await Get(app, path, accept);

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		response.Headers.Location!.ToString().Should().Contain("/Account/Login");
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
	}

	[Test]
	public async Task A_client_that_may_not_is_told_so()
	{
		await using var app = await Start();

		using var response = await Get(app, "/memos/1", "application/json", await SignIn(app), "X-Forbid");

		response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
	}

	[Test]
	public async Task A_browser_is_still_redirected()
	{
		await using var app = await Start();

		using var anonymous = await Get(app, "/memos/1", "text/html");
		using var forbidden = await Get(app, "/memos/1", "text/html", await SignIn(app), "X-Forbid");

		anonymous.StatusCode.Should().Be(HttpStatusCode.Redirect);
		anonymous.Headers.Location!.ToString().Should().Contain("/Account/Login");
		forbidden.StatusCode.Should().Be(HttpStatusCode.Redirect);
		forbidden.Headers.Location!.ToString().Should().Contain("/Account/AccessDenied");
	}

	[Test]
	public async Task Htmx_sends_the_whole_page_to_sign_in()
	{
		await using var app = await Start();

		using var response = await Get(app, "/memos/1", "text/html", null, "HX-Request");

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		response.Headers.GetValues("HX-Redirect").Single().Should().Contain("/Account/Login");
		response.Headers.Location.Should().BeNull();
	}

	[Test]
	public async Task A_refusal_that_says_nothing_gets_a_page()
	{
		await using var app = await Start(
			services => services.Configure<CookieAuthenticationOptions>(
				CookieAuthenticationDefaults.AuthenticationScheme,
				o => o.Events.OnRedirectToAccessDenied = context =>
				{
					context.Response.StatusCode = StatusCodes.Status403Forbidden;
					return Task.CompletedTask;
				}
			)
		);

		using var response = await Get(app, "/memos/1", "text/html", await SignIn(app), "X-Forbid");

		response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		(await response.Content.ReadAsStringAsync()).Should().Contain("<h1>");
	}

	[Test]
	public async Task An_endpoint_of_the_app_is_left_alone()
	{
		await using var app = await Start();

		using var response = await Get(app, "/plain", "application/json");

		response.StatusCode.Should().Be(HttpStatusCode.Redirect);
	}

	private sealed class Recording : IAuthorizationMiddlewareResultHandler
	{
		public int Seen;

		public Task HandleAsync(
			RequestDelegate next,
			HttpContext context,
			AuthorizationPolicy policy,
			Microsoft.AspNetCore.Authorization.Policy.PolicyAuthorizationResult authorizeResult
		)
		{
			Seen++;
			return new Microsoft.AspNetCore.Authorization.Policy.AuthorizationMiddlewareResultHandler().HandleAsync(next, context, policy, authorizeResult);
		}
	}

	[Test]
	public async Task A_handler_the_app_registered_still_runs()
	{
		var recording = new Recording();
		await using var app = await Start(services => services.AddSingleton<IAuthorizationMiddlewareResultHandler>(recording));

		using var response = await Get(app, "/memos/1", "application/json");

		(recording.Seen, response.StatusCode).Should().Be((1, HttpStatusCode.Unauthorized));
	}

	[Test]
	public async Task It_does_not_matter_whether_modules_or_authorization_are_added_first()
	{
		await using var app = await Start(services => services.AddModules());

		using var response = await Get(app, "/memos/1", "application/json");

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}
}
