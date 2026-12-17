using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Auth;
using Nullean.Plumb.Proxy;

namespace Nullean.Plumb.Tests;

public partial class SignInTests
{
	private const string Issuer = "https://idp.test";

	/// <summary>The app, the provider and a browser that keeps cookies and follows nothing by itself.</summary>
	private sealed class Site(WebApplication app, WebApplication idp, FakeProvider provider) : IAsyncDisposable
	{
		private readonly Dictionary<string, string> _cookies = [];
		private readonly HttpClient _client = new(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://app.test") };

		public FakeProvider Provider => provider;

		/// <summary>Every <c>Set-Cookie</c> the app has sent, as it was sent.</summary>
		public List<string> CookieHeaders { get; } = [];

		public HttpClient Client => _client;

		public static async Task<Site> Start(bool oidc = true, bool github = false, Action<AuthBuilder>? also = null)
		{
			var provider = new FakeProvider();
			var other = WebApplication.CreateBuilder();
			other.WebHost.UseTestServer();
			var idp = other.Build();
			provider.Map(idp, Issuer);
			await idp.StartAsync();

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
			builder
				.Services
				.AddModules()
				.AddJson()
				.AddHtml()
				.AddAuth(auth =>
				{
					if (oidc)
					{
						_ = auth.OpenIdConnect("idp", "The provider", o =>
						{
							o.Authority = Issuer;
							o.ClientId = "plumb";
							o.ClientSecret = "secret";
							o.BackchannelHttpHandler = idp.GetTestServer().CreateHandler();
						});
					}
					if (github)
					{
						_ = auth.GitHub(o =>
						{
							o.ClientId = "plumb";
							o.ClientSecret = "secret";
							o.TokenEndpoint = $"{Issuer}/token";
							o.UserInformationEndpoint = $"{Issuer}/user";
							o.BackchannelHttpHandler = idp.GetTestServer().CreateHandler();
						});
					}
					also?.Invoke(auth);
				});
			builder.Services.AddAuthorization(o => o.AddPolicy(DiariesModule.Policy, p => p.AddRequirements(new AuthorOnly())));
			var app = builder.Build();
			app.MapSignIn();
			app.MapGet(
				"/me",
				(RequestDelegate)(context => context.Response.WriteAsync(
					$"{context.User.Identity?.Name}|{context.User.IsInRole("editor")}|" + string.Join(
						",",
						context.User.Claims.Select(c => $"{c.Type}={c.Value}")
					)
				))
			).RequireAuthorization();
			app.MapGet("/button", (RequestDelegate)(context => context.WriteHtmlButton()));
			app.MapModules();
			await app.StartAsync();
			return new Site(app, idp, provider);
		}

		public async Task<HttpResponseMessage> Send(HttpMethod method, string url, HttpContent? content = null, string accept = "text/html")
		{
			using var request = new HttpRequestMessage(method, url) { Content = content };
			request.Headers.Accept.ParseAdd(accept);
			if (_cookies.Count > 0)
				request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
			var response = await _client.SendAsync(request);
			if (response.Headers.TryGetValues("Set-Cookie", out var set))
			{
				foreach (var cookie in set)
				{
					CookieHeaders.Add(cookie);
					var pair = cookie.Split(';')[0].Split('=', 2);
					if (pair[1].Length == 0)
						_ = _cookies.Remove(pair[0]);
					else
						_cookies[pair[0]] = pair[1];
				}
			}
			return response;
		}

		public Task<HttpResponseMessage> Get(string url, string accept = "text/html") => Send(HttpMethod.Get, url, accept: accept);

		/// <summary>From <c>/login</c> to the provider and back; answers with where the app sends the browser afterwards.</summary>
		public async Task<string> SignIn(string login, string callback = "/signin-idp")
		{
			using var challenge = await Get(login);
			var asked = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
			Provider.Nonce = asked.TryGetValue("nonce", out var nonce) ? nonce.ToString() : "";
			var answer = new Dictionary<string, string> { ["code"] = "a-code", ["state"] = asked["state"].ToString() };

			using var response = asked.TryGetValue("response_mode", out var mode) && mode == "form_post" || callback == "/signin-idp" &&
				!asked.ContainsKey("response_mode")
				? await Send(HttpMethod.Post, callback, new FormUrlEncodedContent(answer))
				: await Get(QueryHelpers.AddQueryString(callback, answer!));
			return response.Headers.Location!.ToString();
		}

		public async ValueTask DisposeAsync()
		{
			_client.Dispose();
			await app.DisposeAsync();
			await idp.DisposeAsync();
			provider.Dispose();
		}
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	[Test]
	public async Task A_user_signs_in_and_comes_back_to_where_they_were()
	{
		await using var site = await Site.Start();

		using var challenged = await site.Get("/me");
		var login = challenged.Headers.Location!.PathAndQuery;
		var back = await site.SignIn(login);
		using var me = await site.Get(back);

		login.Should().StartWith("/login?ReturnUrl=%2Fme");
		back.Should().Be("/me");
		(await me.Content.ReadAsStringAsync()).Should().StartWith("ada@example.test|True|").And.Contain("role=editor").And.Contain("sub=42");
	}

	[Test]
	public async Task GitHub_signs_in_with_the_same_claims()
	{
		await using var site = await Site.Start(oidc: false, github: true);

		var back = await site.SignIn("/login?returnUrl=%2Fme", "/signin-github");
		using var me = await site.Get(back);

		(await me.Content.ReadAsStringAsync()).Should().StartWith("octo|False|").And.Contain("sub=7").And.Contain("preferred_username=octo");
		site.Provider.AuthorizationSeen.Should().Be("Bearer an-access-token");
	}

	[Test]
	public async Task The_app_adds_claims_as_a_user_signs_in()
	{
		await using var site = await Site.Start(also: auth => auth.Claims((identity, _) =>
		{
			identity.AddClaim(new(SignInClaims.Role, $"of-{identity.Name}"));
			return ValueTask.CompletedTask;
		}));

		await site.SignIn("/login");
		using var me = await site.Get("/me");

		(await me.Content.ReadAsStringAsync()).Should().Contain("role=of-ada@example.test");
	}

	[Test]
	[Arguments("https://elsewhere.test/")]
	[Arguments("//elsewhere.test/")]
	[Arguments("/\\elsewhere.test/")]
	[Arguments("/\t/elsewhere.test/")]
	public async Task A_return_url_cannot_leave_the_app(string returnUrl)
	{
		await using var site = await Site.Start();

		var back = await site.SignIn($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");

		back.Should().Be("/");
	}

	[Test]
	public async Task Htmx_is_told_to_go_to_the_provider_itself()
	{
		await using var site = await Site.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/login?returnUrl=%2Fme");
		request.Headers.Add("HX-Request", "true");
		request.Headers.Add("HX-Boosted", "true");

		using var response = await site.Client.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.GetValues("HX-Redirect").Single().Should().Be("/login?returnUrl=%2Fme");
	}

	[Test]
	public async Task With_two_providers_the_user_is_asked_which()
	{
		await using var site = await Site.Start(github: true);

		using var choose = await site.Get("/login?returnUrl=%2Fme");
		var page = await choose.Content.ReadAsStringAsync();
		using var chosen = await site.Get("/login?provider=github&returnUrl=%2Fme");

		page.Should().Contain("Continue with The provider").And.Contain("Continue with GitHub").And.Contain("provider=github&amp;returnUrl=%2Fme");
		chosen.Headers.Location!.Host.Should().Be("github.com");
	}

	[Test]
	public async Task Signing_out_needs_the_token_and_ends_the_session()
	{
		await using var site = await Site.Start();
		await site.SignIn("/login");

		using var forged = await site.Send(HttpMethod.Post, "/logout", new FormUrlEncodedContent([]));
		using var still = await site.Get("/me");
		using var page = await site.Get("/button");
		var token = Token().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
		using var signedOut = await site.Send(HttpMethod.Post, "/logout", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
		using var gone = await site.Get("/me");

		(forged.StatusCode, still.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.OK));
		signedOut.Headers.Location!.ToString().Should().Be("/");
		gone.StatusCode.Should().Be(HttpStatusCode.Redirect);
	}

	[Test]
	public async Task Signing_out_sends_Clear_Site_Data_when_asked_and_not_otherwise()
	{
		await using var asked = await Site.Start(also: auth => auth.ClearSiteDataOnSignOut());
		await using var some = await Site.Start(also: auth => auth.ClearSiteDataOnSignOut("cache"));
		await using var plain = await Site.Start();

		var header = async (Site site) =>
		{
			await site.SignIn("/login");
			using var page = await site.Get("/button");
			var token = Token().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
			using var response = await site.Send(HttpMethod.Post, "/logout", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
			return response.Headers.TryGetValues("Clear-Site-Data", out var v) ? string.Join(",", v) : null;
		};

		(await header(asked)).Should().Be("\"cache\", \"cookies\", \"storage\"");
		(await header(some)).Should().Be("\"cache\"");
		(await header(plain)).Should().BeNull();
	}

	[Test]
	public async Task The_session_cookie_can_be_a_host_cookie()
	{
		await using var site = await Site.Start(also: auth => auth.HostCookie());

		await site.SignIn("/login");
		using var response = await site.Get("/me");

		site.CookieHeaders.Should().Contain(c => c.StartsWith("__Host-plumb=", StringComparison.Ordinal));
		site
			.CookieHeaders
			.Single(c => c.StartsWith("__Host-plumb=", StringComparison.Ordinal))
			.ToLowerInvariant()
			.Should()
			.Contain("; secure")
			.And
			.Contain("; httponly")
			.And
			.Contain("; samesite=lax")
			.And
			.Contain("; path=/")
			.And
			.NotContain("domain=");
		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_refusal_at_the_provider_is_a_page()
	{
		await using var site = await Site.Start();
		using var challenge = await site.Get("/login");
		var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();

		using var back = await site.Send(HttpMethod.Post, "/signin-idp", new FormUrlEncodedContent([new("error", "access_denied"), new("state", state)]));
		using var page = await site.Get(back.Headers.Location!.ToString());

		(await page.Content.ReadAsStringAsync()).Should().Contain("Signing in did not work.");
	}

	[Test]
	public async Task A_json_client_is_not_sent_to_sign_in()
	{
		await using var site = await Site.Start();

		using var response = await site.Get("/diaries/1", "application/json");

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
	}
}

internal static class SignInTestPages
{
	public static Task WriteHtmlButton(this HttpContext context)
	{
		context.Response.ContentType = "text/html";
		using var writer = new StringWriter();
		context.SignOutButton().WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
		return context.Response.WriteAsync(writer.ToString());
	}
}
