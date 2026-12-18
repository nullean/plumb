using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

public sealed class InstallableTests
{
	private static async Task<WebApplication> Start(Action<InstallableOptions>? configure = null, string? pathBase = null)
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder
			.Services
			.AddModules()
			.AddJson()
			.AddHtml()
			.WithInstallable(o =>
			{
				o.Name = "Jot notes";
				o.ShortName = "Jot";
				o.ThemeColor = "#0b5fff";
				o.Icons.Add(new AppIcon("/icons/192.png", "192x192"));
				o.Icons.Add(new AppIcon("/icons/512.png", "512x512") { Maskable = true });
				configure?.Invoke(o);
			});
		var app = builder.Build();
		if (pathBase is not null)
			_ = app.UsePathBase(pathBase);
		app.MapModules();
		await app.StartAsync();
		return app;
	}

	private static async Task<(HttpResponseMessage Response, string Body)> Get(WebApplication app, string path, string accept = "*/*")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		var response = await app.GetTestClient().SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_manifest_names_the_app_and_its_icons_under_the_path_base()
	{
		await using var app = await Start(pathBase: "/shop");

		var (response, body) = await Get(app, "/shop/manifest.webmanifest");
		using var json = JsonDocument.Parse(body);
		var root = json.RootElement;

		response.Content.Headers.ContentType!.MediaType.Should().Be("application/manifest+json");
		root.GetProperty("name").GetString().Should().Be("Jot notes");
		root.GetProperty("short_name").GetString().Should().Be("Jot");
		root.GetProperty("start_url").GetString().Should().Be("/shop/");
		root.GetProperty("scope").GetString().Should().Be("/shop/");
		root.GetProperty("display").GetString().Should().Be("standalone");
		root.GetProperty("theme_color").GetString().Should().Be("#0b5fff");
		root.GetProperty("icons").EnumerateArray().Select(i => i.GetProperty("src").GetString()).Should().Equal("/shop/icons/192.png", "/shop/icons/512.png");
		root.GetProperty("icons")[1].GetProperty("purpose").GetString().Should().Be("maskable");
		root.GetProperty("icons")[0].TryGetProperty("purpose", out _).Should().BeFalse();
	}

	[Test]
	public async Task The_worker_is_looked_for_again_each_time_and_answers_a_page_it_cannot_reach_with_the_offline_one()
	{
		await using var app = await Start();

		var (response, script) = await Get(app, "/sw.js");
		var (register, registerScript) = await Get(app, "/_plumb/pwa.js");

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
		response.Headers.CacheControl!.NoCache.Should().BeTrue();
		script.Should().Contain("\"/_plumb/offline\"").And.Contain("mode !== \"navigate\"").And.Contain("caches.match(OFFLINE)");
		register.Headers.CacheControl!.MaxAge.Should().BeGreaterThan(TimeSpan.Zero);
		registerScript.Should().Contain("serviceWorker.register");
	}

	[Test]
	public async Task Under_a_path_base_the_worker_fetches_the_offline_page_from_there()
	{
		await using var app = await Start(pathBase: "/shop");

		var (_, script) = await Get(app, "/shop/sw.js");

		script.Should().Contain("\"/shop/_plumb/offline\"");
	}

	[Test]
	public async Task The_offline_page_is_a_page_and_its_words_are_encoded()
	{
		await using var app = await Start(o =>
		{
			o.Name = "<b>Jot</b> & co";
			o.OfflineMessage = "Gone <fishing>";
		});

		var (response, page) = await Get(app, "/_plumb/offline", "text/html");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		page.Should().Contain("&lt;b&gt;Jot&lt;/b&gt; &amp; co").And.Contain("Gone &lt;fishing&gt;").And.NotContain("<b>Jot").And.Contain("lang=\"en\"");
	}

	[Test]
	public async Task Every_html_page_links_the_manifest_names_the_colour_and_registers_the_worker()
	{
		await using var app = await Start(pathBase: "/shop");

		var (_, page) = await Get(app, "/shop/widgets/", "text/html");

		page.Should().Contain("<link rel=\"manifest\" href=\"/shop/manifest.webmanifest\">").And.Contain("<meta name=\"theme-color\" content=\"#0b5fff\">");
		page.Should().Contain("<script src=\"/shop/_plumb/pwa.js\" data-worker=\"/shop/sw.js\" data-scope=\"/shop/\" defer></script>");
	}

	[Test]
	public async Task A_post_to_these_addresses_is_not_answered_by_them()
	{
		await using var app = await Start();

		using var response = await app.GetTestClient().PostAsync("/sw.js", new StringContent(""));

		response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	[Arguments("", "#0b5fff", "standalone", "/i.png", "192x192")]
	[Arguments("a\nb", "#0b5fff", "standalone", "/i.png", "192x192")]
	[Arguments("Jot", "blue", "standalone", "/i.png", "192x192")]
	[Arguments("Jot", "#12", "standalone", "/i.png", "192x192")]
	[Arguments("Jot", "#0b5fff", "kiosk", "/i.png", "192x192")]
	[Arguments("Jot", "#0b5fff", "standalone", "//evil.test/i.png", "192x192")]
	[Arguments("Jot", "#0b5fff", "standalone", "http://x.test/i.png", "192x192")]
	[Arguments("Jot", "#0b5fff", "standalone", "/i.png", "big")]
	public async Task A_manifest_that_browsers_would_ignore_is_refused_when_the_app_starts(
		string name,
		string colour,
		string display,
		string icon,
		string sizes
	)
	{
		var start =
			() => Start(o =>
			{
				o.Name = name;
				o.ThemeColor = colour;
				o.Display = display;
				o.Icons.Clear();
				o.Icons.Add(new AppIcon(icon, sizes));
			});

		await start.Should().ThrowAsync<InvalidOperationException>();
	}

	[Test]
	public async Task Whatever_the_name_is_the_manifest_reads_back_as_it_and_no_page_carries_it_as_markup()
	{
		var name = Gen.Char["abc <>&\"'\\/ é日"].List[1, 20].Select(c => string.Concat(c).Trim()).Where(t => t.Length > 0);

		await name.SampleAsync(
			async text =>
			{
				await using var app = await Start(o => o.Name = text);

				var (_, manifest) = await Get(app, "/manifest.webmanifest");
				var (_, offline) = await Get(app, "/_plumb/offline", "text/html");

				JsonDocument.Parse(manifest).RootElement.GetProperty("name").GetString().Should().Be(text);
				// in the heading the name is text: encoded, so whatever it holds cannot open a tag
				offline.Should().Contain($"<h1>{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(text)}</h1>");
				offline.Should().NotContain("<script").And.NotContain("<img");
			},
			iter: 40
		);
	}
}
