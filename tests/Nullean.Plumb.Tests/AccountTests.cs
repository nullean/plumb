using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Auth;

namespace Nullean.Plumb.Tests;

public sealed partial class AccountTests
{
	private sealed class ManualTime : TimeProvider
	{
		private DateTimeOffset _now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

		public override DateTimeOffset GetUtcNow() => _now;

		public void Advance(TimeSpan by) => _now += by;
	}

	/// <summary>A browser that keeps its cookies and follows nothing by itself.</summary>
	private sealed class Browser(HttpClient client)
	{
		private readonly Dictionary<string, string> _cookies = [];

		public async Task<(HttpResponseMessage Response, string Body)> Send(HttpRequestMessage request)
		{
			if (_cookies.Count > 0)
				request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
			var response = await client.SendAsync(request);
			if (response.Headers.TryGetValues("Set-Cookie", out var set))
			{
				foreach (var header in set)
				{
					var pair = header.Split(';')[0].Split('=', 2);
					if (header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || pair[1].Length == 0)
						_ = _cookies.Remove(pair[0]);
					else
						_cookies[pair[0]] = pair[1];
				}
			}
			return (response, await response.Content.ReadAsStringAsync());
		}

		public Task<(HttpResponseMessage Response, string Body)> Get(string path) => Send(new HttpRequestMessage(HttpMethod.Get, path));

		/// <summary>Posts a form the way a page does: it reads the page for the token first, unless told not to.</summary>
		public async Task<(HttpResponseMessage Response, string Body)> Post(string path, string from, bool token = true, params (string, string)[] fields)
		{
			var form = new List<KeyValuePair<string, string>>(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
			if (token)
			{
				var (_, page) = await Get(from);
				form.Add(new("__RequestVerificationToken", Token().Match(page).Groups[1].Value));
			}
			return await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) });
		}
	}

	private sealed class Site(WebApplication app, ManualTime time, InMemoryAccountStore store) : IAsyncDisposable
	{
		public ManualTime Time => time;

		public InMemoryAccountStore Store => store;

		public MemoryMailSender Mail => app.Services.GetRequiredService<MemoryMailSender>();

		public Task<int> Deliver() => app.Services.GetRequiredService<IMailOutbox>().DeliverAsync();

		public Browser Browser() => new(new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("https://app.test") });

		public ValueTask DisposeAsync() => app.DisposeAsync();

		public static async Task<Site> Start(Action<AccountOptions>? configure = null, bool mail = true, bool baseUrl = true)
		{
			var time = new ManualTime();
			var store = new InMemoryAccountStore();
			var builder = WebApplication.CreateBuilder();
			_ = builder.WebHost.UseTestServer();
			Host.Services(builder);
			builder.Services.AddSingleton<TimeProvider>(time);
			builder.Services.AddSingleton<IAccountStore>(store);
			var plumb = builder.Services.AddModules().AddJson().AddHtml();
			if (mail)
			{
				_ = plumb.AddMail(o =>
				{
					_ = o.Memory();
					o.Run = false;
				});
			}
			_ = plumb.AddAuth(auth => auth.LocalAccounts(o =>
			{
				o.BaseUrl = baseUrl ? "https://app.test" : null;
				o.HashRounds = 1_000;
				configure?.Invoke(o);
			}));
			var app = builder.Build();
			app.UseAuthentication();
			app.UseAuthorization();
			_ = app.MapSignIn();
			_ = app.MapGet("/secret", (HttpContext context) => $"hello {context.User.Identity?.Name}").RequireAuthorization();
			await app.StartAsync();
			return new Site(app, time, store);
		}
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	[GeneratedRegex(@"https://app\.test(/\w+)\?token=(\S+)")]
	private static partial Regex Link();

	private const string Good = "correct horse battery";

	private static async Task<(string Path, string Token)> LinkIn(Site site, string to)
	{
		_ = await site.Deliver();
		var mail = site.Mail.Sent.Last(m => m.To == to);
		var match = Link().Match(mail.Text);
		return (match.Groups[1].Value, Uri.UnescapeDataString(match.Groups[2].Value));
	}

	private static async Task Register(Site site, Browser browser, string email = "ada@example.com", string password = Good)
	{
		using var response = (await browser.Post("/register", "/register", true, ("email", email), ("password", password))).Response;
		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	private static async Task Confirm(Site site, Browser browser, string email = "ada@example.com")
	{
		var (path, token) = await LinkIn(site, email);
		var (page, _) = await browser.Get($"{path}?token={Uri.EscapeDataString(token)}");
		page.StatusCode.Should().Be(HttpStatusCode.OK);
		var done = await browser.Post(path, $"{path}?token={Uri.EscapeDataString(token)}", true, ("token", token));
		done.Response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	private static Task<(HttpResponseMessage Response, string Body)> SignIn(
		Browser browser,
		string email = "ada@example.com",
		string password = Good,
		string back = "/secret"
	) => browser.Post("/login/password", "/login", true, ("email", email), ("password", password), ("returnUrl", back));

	[Test]
	public async Task A_new_account_cannot_sign_in_until_the_link_in_the_mail_has_been_followed()
	{
		await using var site = await Site.Start();
		var browser = site.Browser();

		await Register(site, browser);
		var early = await SignIn(browser);
		await Confirm(site, browser);
		var late = await SignIn(browser);
		var secret = await browser.Get("/secret");

		early.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		late.Response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		late.Response.Headers.Location!.ToString().Should().Be("/secret");
		secret.Body.Should().Be("hello ada@example.com");
	}

	[Test]
	public async Task What_is_kept_is_a_hash_and_the_link_is_the_apps_own_address()
	{
		await using var site = await Site.Start();

		await Register(site, site.Browser());
		_ = await site.Deliver();

		var account = site.Store.All.Single();
		account.PasswordHash.Should().StartWith("v1.1000.").And.NotContain(Good);
		site.Mail.Sent.Single().Text.Should().Contain("https://app.test/confirm?token=");
	}

	[Test]
	public async Task Registering_an_address_that_has_an_account_looks_the_same_and_sends_nothing()
	{
		await using var site = await Site.Start();
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);
		var mails = site.Mail.Sent.Count;

		var again = await browser.Post("/register", "/register", true, ("email", "ada@example.com"), ("password", "another long password"));
		var fresh = await browser.Post("/register", "/register", true, ("email", "grace@example.com"), ("password", "another long password"));
		_ = await site.Deliver();

		again.Response.StatusCode.Should().Be(fresh.Response.StatusCode);
		Strip(again.Body).Should().Be(Strip(fresh.Body));
		site.Mail.Sent.Count.Should().Be(mails + 1);
		site.Store.All.Should().HaveCount(2);
	}

	private static string Strip(string html) => Token().Replace(html, "");

	[Test]
	public async Task A_wrong_password_and_an_unknown_address_are_answered_the_same()
	{
		await using var site = await Site.Start();
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);

		var wrong = await SignIn(browser, password: "not the password");
		var unknown = await SignIn(browser, email: "nobody@example.com", password: "not the password");

		wrong.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		unknown.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		Strip(wrong.Body)
			.Replace("ada@example.com", "X", StringComparison.Ordinal)
			.Should()
			.Be(Strip(unknown.Body).Replace("nobody@example.com", "X", StringComparison.Ordinal));
	}

	[Test]
	public async Task After_so_many_wrong_passwords_the_right_one_is_not_enough_until_the_lock_ends()
	{
		await using var site = await Site.Start(o =>
		{
			o.MaxFailedAttempts = 3;
			o.LockoutFor = TimeSpan.FromMinutes(10);
		});
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);

		for (var i = 0; i < 3; i++)
			_ = await SignIn(browser, password: "wrong wrong wrong");
		var locked = await SignIn(browser);
		site.Time.Advance(TimeSpan.FromMinutes(11));
		var open = await SignIn(browser);

		locked.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		open.Response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
	}

	[Test]
	public async Task A_wrong_password_in_between_does_not_add_up_with_one_a_day_later_because_a_right_one_clears_it()
	{
		await using var site = await Site.Start(o => o.MaxFailedAttempts = 3);
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);

		for (var round = 0; round < 3; round++)
		{
			_ = await SignIn(browser, password: "wrong wrong wrong");
			_ = await SignIn(browser, password: "wrong wrong wrong");
			(await SignIn(browser)).Response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		}
	}

	[Test]
	public async Task A_forgotten_password_is_reset_by_the_link_once_and_the_old_password_stops_working()
	{
		await using var site = await Site.Start();
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);

		_ = await browser.Post("/forgot", "/forgot", true, ("email", "ada@example.com"));
		var (path, token) = await LinkIn(site, "ada@example.com");
		path.Should().Be("/reset");
		var reset = await browser.Post("/reset", $"/reset?token={Uri.EscapeDataString(token)}", true, ("token", token), ("password", "a brand new password"));
		var again = await browser.Post("/reset", $"/reset?token={Uri.EscapeDataString(token)}", true, ("token", token), ("password", "yet another password"));
		var old = await SignIn(browser);
		var fresh = await SignIn(browser, password: "a brand new password");

		reset.Response.StatusCode.Should().Be(HttpStatusCode.OK);
		again.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		old.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		fresh.Response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
	}

	[Test]
	public async Task Asking_for_a_reset_of_an_address_nobody_has_answers_the_same_and_sends_nothing()
	{
		await using var site = await Site.Start();
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);
		var before = site.Mail.Sent.Count;

		var known = await browser.Post("/forgot", "/forgot", true, ("email", "ada@example.com"));
		var unknown = await browser.Post("/forgot", "/forgot", true, ("email", "nobody@example.com"));
		_ = await site.Deliver();

		Strip(known.Body).Should().Be(Strip(unknown.Body));
		site.Mail.Sent.Count.Should().Be(before + 1);
	}

	[Test]
	public async Task A_reset_ends_the_sessions_of_whoever_had_the_old_password()
	{
		await using var site = await Site.Start();
		var owner = site.Browser();
		var thief = site.Browser();
		await Register(site, owner);
		await Confirm(site, owner);
		_ = await SignIn(thief);
		(await thief.Get("/secret")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

		_ = await owner.Post("/forgot", "/forgot", true, ("email", "ada@example.com"));
		var (_, token) = await LinkIn(site, "ada@example.com");
		_ = await owner.Post("/reset", $"/reset?token={Uri.EscapeDataString(token)}", true, ("token", token), ("password", "a brand new password"));

		var after = await thief.Get("/secret");
		after.Response.StatusCode.Should().Be(HttpStatusCode.Redirect);
		after.Response.Headers.Location!.ToString().Should().Contain("/login");
	}

	[Test]
	public async Task A_password_changed_when_signed_in_needs_the_old_one_and_signs_the_other_sessions_out()
	{
		await using var site = await Site.Start();
		var here = site.Browser();
		var elsewhere = site.Browser();
		await Register(site, here);
		await Confirm(site, here);
		_ = await SignIn(here);
		_ = await SignIn(elsewhere);

		var wrong = await here.Post("/password", "/login", true, ("current", "not it at all"), ("password", "a brand new password"));
		var right = await here.Post("/password", "/login", true, ("current", Good), ("password", "a brand new password"));

		wrong.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		right.Response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await here.Get("/secret")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await elsewhere.Get("/secret")).Response.StatusCode.Should().Be(HttpStatusCode.Redirect);
		(await SignIn(site.Browser(), password: "a brand new password")).Response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
	}

	[Test]
	public async Task Changing_a_password_needs_a_session()
	{
		await using var site = await Site.Start();

		var anonymous = await site.Browser().Post("/password", "/login", true, ("current", Good), ("password", "a brand new password"));

		anonymous.Response.StatusCode.Should().Be(HttpStatusCode.Redirect);
	}

	[Test]
	public async Task A_link_that_was_changed_or_has_expired_or_is_for_something_else_does_nothing()
	{
		await using var site = await Site.Start(o => o.ResetLifetime = TimeSpan.FromMilliseconds(1));
		var browser = site.Browser();
		await Register(site, browser);
		var (_, confirm) = await LinkIn(site, "ada@example.com");
		_ = await browser.Post("/forgot", "/forgot", true, ("email", "ada@example.com"));
		var (_, reset) = await LinkIn(site, "ada@example.com");
		await Task.Delay(100);

		var tampered = await browser.Post("/confirm", "/confirm", true, ("token", confirm[..^2] + "xx"));
		var expired = await browser.Post("/reset", "/reset", true, ("token", reset), ("password", "a brand new password"));
		var wrongPurpose = await browser.Post("/reset", "/reset", true, ("token", confirm), ("password", "a brand new password"));
		var nonsense = await browser.Post("/confirm", "/confirm", true, ("token", "not a token"));

		foreach (var (response, _) in new[] { tampered, expired, wrongPurpose, nonsense })
			response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		site.Store.All.Single().EmailConfirmed.Should().BeFalse();
	}

	[Test]
	public async Task A_form_without_the_token_is_refused()
	{
		await using var site = await Site.Start();

		var register = await site.Browser().Post("/register", "/register", false, ("email", "ada@example.com"), ("password", Good));
		var login = await site.Browser().Post("/login/password", "/login", false, ("email", "ada@example.com"), ("password", Good));

		register.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		login.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		site.Store.All.Should().BeEmpty();
	}

	[Test]
	[Arguments("short")]
	[Arguments("ada@example.com")]
	public async Task A_password_that_is_too_short_or_is_the_address_is_not_accepted(string password)
	{
		await using var site = await Site.Start(o => o.MinPasswordLength = 10);

		var result = await site.Browser().Post("/register", "/register", true, ("email", "ada@example.com"), ("password", password));

		result.Response.StatusCode.Should().Be((HttpStatusCode)422);
		site.Store.All.Should().BeEmpty();
	}

	[Test]
	[Arguments("//evil.example/x")]
	[Arguments("https://evil.example/x")]
	[Arguments("/\\evil.example")]
	public async Task Signing_in_goes_back_to_a_path_of_the_app_and_nowhere_else(string back)
	{
		await using var site = await Site.Start();
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);

		var result = await SignIn(browser, back: back);

		result.Response.Headers.Location!.ToString().Should().Be("/");
	}

	[Test]
	public async Task The_login_page_has_the_password_form_and_the_app_does_not_start_without_what_it_needs()
	{
		await using var site = await Site.Start();
		var page = await site.Browser().Get("/login");
		var noUrl = async () => await Site.Start(baseUrl: false);
		var noMail = async () => await Site.Start(mail: false);
		var weak = async () => await Site.Start(o => o.HashRounds = 10);

		page.Body.Should().Contain("name=\"password\"").And.Contain("/login/password").And.Contain("Create an account");
		(await noUrl.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("BaseUrl");
		(await noMail.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("AddMail");
		(await weak.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("1,000");
	}

	[Test]
	public async Task Registration_can_be_left_to_the_app()
	{
		await using var site = await Site.Start(o => o.AllowRegistration = false);

		var page = await site.Browser().Get("/register");
		var login = await site.Browser().Get("/login");

		page.Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		login.Body.Should().NotContain("Create an account");
	}

	[Test]
	public void A_hash_is_made_afresh_each_time_verifies_only_its_password_and_a_cheap_one_is_made_again()
	{
		var password = Gen.Char["abcXYZ 0189!é日"].List[1, 30].Select(c => string.Concat(c));

		password.Sample(
			p =>
			{
				var one = PasswordHasher.Hash(p, 1_000);
				var two = PasswordHasher.Hash(p, 1_000);

				one.Should().NotBe(two);
				PasswordHasher.Verify(p, one).Should().BeTrue();
				PasswordHasher.Verify(p + "x", one).Should().BeFalse();
				PasswordHasher.NeedsRehash(one, 1_000).Should().BeFalse();
				PasswordHasher.NeedsRehash(one, 2_000).Should().BeTrue();
			},
			iter: 15
		);
	}

	[Test]
	[Arguments("")]
	[Arguments("plaintext")]
	[Arguments("v1.1000.%%%.%%%")]
	[Arguments("v1.0.AAAA.AAAA")]
	[Arguments("v2.1000.AAAA.AAAA")]
	public void A_stored_value_that_is_not_a_hash_verifies_nothing_and_asks_to_be_made_again(string stored)
	{
		PasswordHasher.Verify("anything", stored).Should().BeFalse();
		PasswordHasher.NeedsRehash(stored).Should().BeTrue();
	}

	[Test]
	public async Task One_address_posting_too_often_is_told_to_wait_and_may_try_again_when_the_window_is_over()
	{
		await using var site = await Site.Start(o => o.MaxRequestsPerAddress = 3);
		var browser = site.Browser();

		var answers = new List<HttpResponseMessage>();
		for (var i = 0; i < 5; i++)
			answers.Add((await browser.Post("/login/password", "/login", false, ("email", "a@example.com"), ("password", "x"))).Response);
		var page = await browser.Get("/login");
		site.Time.Advance(TimeSpan.FromSeconds(61));
		var later = await browser.Post("/login/password", "/login", false, ("email", "a@example.com"), ("password", "x"));

		answers
			.Select(a => a.StatusCode)
			.Should()
			.Equal(
				HttpStatusCode.BadRequest,
				HttpStatusCode.BadRequest,
				HttpStatusCode.BadRequest,
				HttpStatusCode.TooManyRequests,
				HttpStatusCode.TooManyRequests
			);
		answers[3].Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 60);
		page.Response.StatusCode.Should().Be(HttpStatusCode.OK);
		later.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task Every_account_route_that_posts_is_limited_and_the_limit_can_be_turned_off()
	{
		await using var limited = await Site.Start(o => o.MaxRequestsPerAddress = 1);
		await using var free = await Site.Start(o => o.MaxRequestsPerAddress = 0);

		// /password is only reached signed in, and is limited then
		foreach (var path in new[] { "/login/password", "/register", "/confirm", "/forgot", "/reset" })
		{
			var browser = limited.Browser();
			_ = await browser.Post(path, path, false);
			var second = await browser.Post(path, path, false);
			second.Response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, path);
		}
		var open = free.Browser();
		for (var i = 0; i < 30; i++)
			(await open.Post("/forgot", "/forgot", false)).Response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
	}

	[Test]
	public async Task A_mailbox_gets_a_few_reset_mails_an_hour_and_the_page_never_says_which_were_sent()
	{
		await using var site = await Site.Start(o => o.MaxRequestsPerAddress = 0);
		var browser = site.Browser();
		await Register(site, browser);
		await Confirm(site, browser);
		var before = site.Mail.Sent.Count;

		var pages = new List<string>();
		for (var i = 0; i < 6; i++)
			pages.Add(Strip((await browser.Post("/forgot", "/forgot", true, ("email", "ada@example.com"))).Body));
		_ = await site.Deliver();
		var sent = site.Mail.Sent.Count - before;
		site.Time.Advance(TimeSpan.FromMinutes(61));
		_ = await browser.Post("/forgot", "/forgot", true, ("email", "ada@example.com"));
		_ = await site.Deliver();

		sent.Should().Be(3);
		pages.Distinct().Should().HaveCount(1);
		(site.Mail.Sent.Count - before).Should().Be(4);
	}

	[Test]
	public async Task Whatever_the_limit_and_the_number_of_posts_exactly_the_excess_is_refused()
	{
		await Gen.Select(Gen.Int[1, 8], Gen.Int[0, 14]).SampleAsync(
			async t =>
			{
				var (max, posts) = t;
				await using var site = await Site.Start(o => o.MaxRequestsPerAddress = max);
				var browser = site.Browser();

				var refused = 0;
				for (var i = 0; i < posts; i++)
				{
					if ((await browser.Post("/forgot", "/forgot", false)).Response.StatusCode == HttpStatusCode.TooManyRequests)
						refused++;
				}

				refused.Should().Be(Math.Max(0, posts - max));
			},
			iter: 25
		);
	}
}
