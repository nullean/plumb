using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nullean.Plumb.Assets;

namespace Nullean.Plumb.Tests;

/// <summary>The tags in a page's head, and the two ways of working on a frontend: Vite's dev server and a build that watches.</summary>
public class AssetPageTests
{
	private static async Task<WebApplication> Start(Action<AssetOptions> assets, string environment = "Production", string pathBase = "")
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddHtml().AddAssets(assets);
		var app = builder.Build();
		if (pathBase.Length > 0)
		{
			_ = app.UsePathBase(pathBase);
			_ = app.UseRouting();
		}
		_ = app.UseAssets();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapModules();
		_ = app.MapSpa();
		await app.StartAsync();
		return app;
	}

	private static async Task<string> Get(WebApplication app, string path)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		using var response = await app.GetTestClient().SendAsync(request);
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		return await response.Content.ReadAsStringAsync();
	}

	private static string Head(string page) => page[..page.IndexOf("</head>", StringComparison.Ordinal)];

	// a build's output folder, as vite build --watch leaves it
	private sealed class Output : IDisposable
	{
		public string Folder { get; } = Directory.CreateTempSubdirectory("plumb-assets").FullName;

		public void Write(string path, string content)
		{
			var file = Path.Combine(Folder, path);
			_ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
			File.WriteAllText(file, content);
		}

		public void Build(string script)
		{
			Write($"assets/{script}", "console.log('disk')");
			Write(".vite/manifest.json", $$"""{ "src/main.ts": { "file": "assets/{{script}}", "name": "main", "isEntry": true } }""");
		}

		public void Dispose() => Directory.Delete(Folder, recursive: true);
	}

	[Test]
	public async Task A_page_loads_the_entry_its_styles_and_what_it_imports()
	{
		await using var app = await Start(a => a.Entry("src/main.ts"));

		var head = Head(await Get(app, "/widgets/new"));

		head.Should().Contain("htmx-config");
		// each shared chunk once, one that only another shared chunk imports included
		head.Should().Contain(
			string.Concat(
				"<link rel=\"stylesheet\" href=\"/assets/main-Ef56Gh78.css\">",
				"<link rel=\"stylesheet\" href=\"/assets/shared-Cd34Ef56.css\">",
				"<link rel=\"stylesheet\" href=\"/assets/deep-Gh78Ij90.css\">",
				"<script type=\"module\" src=\"/assets/main-Ab12Cd34.js\"></script>",
				"<link rel=\"modulepreload\" href=\"/assets/shared-Cd34Ef56.js\">",
				"<link rel=\"modulepreload\" href=\"/assets/deep-Gh78Ij90.js\">"
			)
		);
		head.Should().NotContain("EventSource");
	}

	[Test]
	public async Task A_stylesheet_entry_is_a_link_and_urls_carry_the_path_base_and_prefix()
	{
		await using var app = await Start(
			a =>
			{
				a.RequestPath = "/app";
				_ = a.Entry("src/styles.css");
			},
			pathBase: "/base"
		);

		var head = Head(await Get(app, "/base/widgets/new"));

		head.Should().Contain("<link rel=\"stylesheet\" href=\"/base/app/assets/styles.css\">").And.NotContain("<script type=\"module\"");
	}

	[Test]
	public async Task An_entry_the_build_does_not_have_stops_the_app()
	{
		var start = () => Start(a => a.Entry("src/mian.ts"));

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("'src/mian.ts' is not in*src/main.ts*");
	}

	[Test]
	public async Task In_development_a_dev_server_serves_the_entries()
	{
		await using var app = await Start(
			a =>
			{
				a.DevServer = new Uri("http://localhost:5173");
				_ = a.Entry("src/main.ts").Entry("src/styles.css");
			},
			Environments.Development
		);

		var head = Head(await Get(app, "/widgets/new"));

		head.Should().Contain(
			"<script type=\"module\" src=\"http://localhost:5173/@vite/client\"></script>" +
				"<script type=\"module\" src=\"http://localhost:5173/src/main.ts\"></script>" +
				"<link rel=\"stylesheet\" href=\"http://localhost:5173/src/styles.css\">"
		);
		head.Should().NotContain("EventSource").And.NotContain("/assets/");
	}

	[Test]
	public async Task Outside_development_neither_a_dev_server_nor_the_output_folder_counts()
	{
		using var output = new Output();
		output.Build("main-Disk1234.js");
		await using var app = await Start(a =>
		{
			a.DevServer = new Uri("http://localhost:5173");
			a.OutputFolder = output.Folder;
			_ = a.Entry("src/main.ts");
		});

		var head = Head(await Get(app, "/widgets/new"));

		head.Should().Contain("/assets/main-Ab12Cd34.js").And.NotContain("5173").And.NotContain("Disk1234").And.NotContain("EventSource");
	}

	[Test]
	public async Task In_development_the_output_folder_comes_first_and_is_read_again_after_a_build()
	{
		using var output = new Output();
		output.Build("main-Disk1234.js");
		await using var app = await Start(
			a =>
			{
				a.OutputFolder = output.Folder;
				_ = a.Entry("src/main.ts");
			},
			Environments.Development
		);

		var first = Head(await Get(app, "/widgets/new"));
		// the embedded files would keep a name like this one for a year
		output.Write("assets/vendor.9d8c7b6a.js", "1");
		using var file = await app.GetTestClient().GetAsync("/assets/vendor.9d8c7b6a.js");
		using var embedded = await app.GetTestClient().GetAsync("/assets/vendor.3f2a9c1b.css");
		output.Build("main-Disk5678.js");
		File.SetLastWriteTimeUtc(Path.Combine(output.Folder, ".vite/manifest.json"), DateTime.UtcNow.AddSeconds(5));
		var second = Head(await Get(app, "/widgets/new"));

		first.Should().Contain("/assets/main-Disk1234.js").And.Contain("new EventSource(\"/_plumb/changes\")");
		second.Should().Contain("/assets/main-Disk5678.js");
		file.Headers.CacheControl!.ToString().Should().Be("no-cache");
		// what the folder lacks still comes from the assembly
		embedded.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_single_page_app_in_watch_mode_refreshes_too()
	{
		using var output = new Output();
		output.Write("index.html", "<html><head><title>disk</title></head><body></body></html>");
		await using var app = await Start(a => a.OutputFolder = output.Folder, Environments.Development);

		var page = await Get(app, "/settings");

		page.Should().Contain("<title>disk</title><script>").And.Contain("EventSource");
	}

	[Test]
	public async Task The_page_is_told_when_the_output_folder_changes()
	{
		using var output = new Output();
		output.Build("main-Disk1234.js");
		await using var app = await Start(a => a.OutputFolder = output.Folder, Environments.Development);
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

		using var response = await app.GetTestClient().GetAsync("/_plumb/changes", HttpCompletionOption.ResponseHeadersRead, limit.Token);
		using var events = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token));
		var before = await events.ReadLineAsync(limit.Token);
		_ = await events.ReadLineAsync(limit.Token);
		File.SetLastWriteTimeUtc(Path.Combine(output.Folder, ".vite/manifest.json"), DateTime.UtcNow.AddSeconds(5));
		var after = await events.ReadLineAsync(limit.Token);

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
		before.Should().StartWith("data: ");
		after.Should().StartWith("data: ").And.NotBe(before);
	}

	[Test]
	public async Task An_open_refresh_connection_does_not_hold_up_a_shutdown()
	{
		using var output = new Output();
		output.Build("main-Disk1234.js");
		var app = await Start(a => a.OutputFolder = output.Folder, Environments.Development);
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var response = await app.GetTestClient().GetAsync("/_plumb/changes", HttpCompletionOption.ResponseHeadersRead, limit.Token);
		using var events = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token));
		_ = await events.ReadLineAsync(limit.Token);
		_ = await events.ReadLineAsync(limit.Token);

		app.Lifetime.StopApplication();
		var end = await events.ReadLineAsync(limit.Token);

		end.Should().BeNull();
		await app.DisposeAsync();
	}
}
