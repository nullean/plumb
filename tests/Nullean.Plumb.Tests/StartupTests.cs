using System.Globalization;
using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Nullean.Plumb.Assets;
using Nullean.Plumb.Auth;

namespace Nullean.Plumb.Tests;

/// <summary>What stops an app at start, with a message that says what to change, rather than a request later.</summary>
public class StartupTests
{
	// takes a service of a module, which AddModules() registers as scoped unless the app has already
	public sealed class Needy(WidgetService widgets)
	{
		public int Count => widgets.All().Count;
	}

	private static async Task<WebApplication> Start(Action<WebApplicationBuilder> services, string environment = "Production")
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = TestJson.Default);
		services(builder);
		var app = builder.Build();
		_ = app.MapGet("/needy", (HttpContext context) => context.RequestServices.GetRequiredService<Needy>().Count.ToString(CultureInfo.InvariantCulture));
		await app.StartAsync();
		return app;
	}

	[Test]
	public async Task A_singleton_that_takes_a_scoped_service_stops_the_app()
	{
		var start =
			() => Start(b =>
			{
				_ = b.Services.AddSingleton<Needy>();
				_ = b.Services.AddModules();
			});

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*scoped service '*WidgetService' from singleton '*Needy'*AddSingleton*");
	}

	[Test]
	public async Task A_singleton_that_takes_a_singleton_starts_and_answers()
	{
		await using var app = await Start(b =>
		{
			_ = b.Services.AddSingleton<WidgetService>();
			_ = b.Services.AddSingleton<Needy>();
			_ = b.Services.AddModules();
		});

		using var response = await app.GetTestClient().GetAsync("/needy");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().Be("1");
	}

	[Test]
	public async Task In_development_the_framework_stops_the_app_itself()
	{
		var start =
			() => Start(
				b =>
				{
					_ = b.Services.AddSingleton<Needy>();
					_ = b.Services.AddModules();
				},
				"Development"
			);

		// the host builds its container with validation on, before Plumb's check would run
		(await start.Should().ThrowAsync<Exception>()).WithMessage("*Cannot consume scoped service*Needy*");
	}

	private static Task<WebApplication> StartAuth(Action<AuthBuilder> auth, Action<IServiceCollection>? services = null) =>
		Start(b =>
		{
			services?.Invoke(b.Services);
			_ = b.Services.AddModules().AddAuth(auth);
		});

	[Test]
	public async Task A_github_sign_in_without_a_secret_stops_the_app()
	{
		var start = () => StartAuth(a => a.GitHub(o => o.ClientId = "id"));

		(await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*ClientSecret is not set*auth.GitHub*GitHub:ClientSecret*");
	}

	[Test]
	public async Task A_github_sign_in_without_an_id_stops_the_app()
	{
		var start = () => StartAuth(a => a.GitHub(o => o.ClientSecret = "secret"));

		(await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*ClientId is not set*auth.GitHub*");
	}

	[Test]
	public async Task An_openid_connect_sign_in_without_an_authority_or_id_stops_the_app()
	{
		var start =
			() => StartAuth(a => a.OpenIdConnect("entra", "Microsoft", _ =>
			{ }));

		var thrown = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;

		thrown.Message.Should().Contain("The Authority of 'entra' is not set").And.Contain("ClientId is not set").And.Contain("o.ClientId");
		thrown.OptionsName.Should().Be("entra");
	}

	[Test]
	public async Task A_provider_with_what_it_needs_starts()
	{
		await using var app = await StartAuth(a =>
		{
			_ = a.GitHub(o =>
			{
				o.ClientId = "id";
				o.ClientSecret = "secret";
			});
			_ = a.OpenIdConnect("entra", "Microsoft", o =>
			{
				o.Authority = "https://idp.test";
				o.ClientId = "id";
			});
		});

		app.Services.GetRequiredService<IOptionsMonitor<OAuthOptions>>().Get("github").ClientId.Should().Be("id");
		app.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("entra").Authority.Should().Be("https://idp.test");
	}

	[Test]
	public async Task A_value_the_app_sets_later_counts()
	{
		await using var app = await StartAuth(
			a => a.GitHub(o => o.ClientId = "id"),
			services => services.Configure<OAuthOptions>("github", o => o.ClientSecret = "from the app")
		);

		app.Services.GetRequiredService<IOptionsMonitor<OAuthOptions>>().Get("github").ClientSecret.Should().Be("from the app");
	}

	[Test]
	public async Task An_api_key_option_with_no_keys_and_no_store_stops_the_app()
	{
		var start = () => StartAuth(a => a.ApiKey());

		(await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Keys is empty and no IApiKeyStore*o.Keys.Add*AddSingleton<IApiKeyStore*");
	}

	[Test]
	public async Task An_api_key_with_no_value_stops_the_app()
	{
		var start = () => StartAuth(a => a.ApiKey(o => o.Keys.Add(new ApiKey("", "bot"))));

		(await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*A key in Keys is empty*");
	}

	[Test]
	public async Task An_api_key_option_with_a_store_alone_starts()
	{
		await using var app = await StartAuth(a => a.ApiKey(), services => services.AddSingleton<IApiKeyStore, Vault>());

		app.Services.GetRequiredService<IOptionsMonitor<ApiKeyOptions>>().Get(ApiKeyDefaults.Scheme).Header.Should().Be("X-Api-Key");
	}

	[Test]
	public async Task An_entry_the_build_lacks_stops_an_app_that_never_calls_UseAssets()
	{
		var start = () => Start(b => _ = b.Services.AddModules().AddAssets(a => a.Entry("src/mian.ts")));

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("'src/mian.ts' is not in*src/main.ts*");
	}

	private sealed class Vault : IApiKeyStore
	{
		public ValueTask<ApiKeyOwner?> Find(string key, CancellationToken cancellationToken) => ValueTask.FromResult<ApiKeyOwner?>(null);
	}
}
