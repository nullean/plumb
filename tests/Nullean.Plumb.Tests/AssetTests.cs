using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Assets;

namespace Nullean.Plumb.Tests;

/// <summary>The frontend embedded in this assembly (the Frontend folder), served.</summary>
public class AssetTests
{
	private const string Immutable = "public, max-age=31536000, immutable";

	private static async Task<WebApplication> Start(Action<AssetOptions>? assets = null, string pathBase = "")
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson().AddAssets(assets);
		var app = builder.Build();
		if (pathBase.Length > 0)
		{
			_ = app.UsePathBase(pathBase);
			_ = app.UseRouting();
		}
		_ = app.UseAssets();
		app.MapModules();
		_ = app.MapSpa();
		_ = app.MapGet("/app-download.svg", () => "from a route");
		await app.StartAsync();
		return app;
	}

	private static async Task<HttpResponseMessage> Send(WebApplication app, string path, string accept = "*/*", HttpMethod? method = null)
	{
		using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		return await app.GetTestClient().SendAsync(request);
	}

	private static string Cache(HttpResponseMessage response) => response.Headers.CacheControl?.ToString() ?? "";

	[Test]
	public async Task A_file_in_a_folder_is_served_with_its_type_and_revalidates()
	{
		await using var app = await Start();

		using var first = await Send(app, "/assets/sub-dir/messages.fr.json");
		using var again = new HttpRequestMessage(HttpMethod.Get, "/assets/sub-dir/messages.fr.json");
		again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
		using var second = await app.GetTestClient().SendAsync(again);

		(await first.Content.ReadAsStringAsync()).Should().Be("""{"hello":"bonjour"}""");
		first.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
		first.Content.Headers.LastModified.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
		second.StatusCode.Should().Be(HttpStatusCode.NotModified);
	}

	[Test]
	[Arguments("/assets/main-Ab12Cd34.js", Immutable)]
	[Arguments("/assets/vendor.3f2a9c1b.css", Immutable)]
	[Arguments("/assets/styles.css", "no-cache")]
	// an entry the config named: eight characters after a dash, but no hash
	[Arguments("/assets/app-download.js", "no-cache")]
	[Arguments("/favicon.svg", "no-cache")]
	[Arguments("/assets/sub-dir/messages.fr.json", "no-cache")]
	[Arguments("/index.html", "no-cache")]
	public async Task Only_a_file_with_a_hash_in_its_name_is_kept(string path, string expected)
	{
		await using var app = await Start();

		using var response = await Send(app, path);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		Cache(response).Should().Be(expected);
	}

	[Test]
	public async Task The_app_may_say_which_files_never_change()
	{
		await using var app = await Start(a => a.Immutable = path => path == "assets/styles.css");

		using var named = await Send(app, "/assets/styles.css");
		using var hashed = await Send(app, "/assets/main-Ab12Cd34.js");

		Cache(named).Should().Be(Immutable);
		Cache(hashed).Should().Be("no-cache");
	}

	[Test]
	public async Task The_builds_manifest_is_not_served()
	{
		await using var app = await Start();

		using var response = await Send(app, "/.vite/manifest.json");

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	[Arguments("/")]
	[Arguments("/settings/profile")]
	public async Task A_browser_asking_for_a_page_gets_the_index(string path)
	{
		await using var app = await Start();

		using var response = await Send(app, path, "text/html,application/xhtml+xml,*/*;q=0.8");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		(await response.Content.ReadAsStringAsync()).Should().Contain("<div id=\"app\">");
		Cache(response).Should().Be("no-cache");
		response.Headers.ETag.Should().NotBeNull();
	}

	[Test]
	[Arguments("/settings", "*/*", "GET")]
	[Arguments("/settings", "application/json", "GET")]
	[Arguments("/settings", "text/html;q=0", "GET")]
	[Arguments("/settings", "text/html", "POST")]
	[Arguments("/api/nothing", "text/html", "GET")]
	[Arguments("/gone-Ab12Cd34.js", "text/html", "GET")]
	public async Task Anything_else_that_is_missing_stays_a_404(string path, string accept, string method)
	{
		await using var app = await Start();

		using var response = await Send(app, path, accept, new HttpMethod(method));

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_modules_route_comes_before_the_index()
	{
		await using var app = await Start();

		using var response = await Send(app, "/widgets", "application/json, text/html");

		response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
	}

	// this assembly has a module over an entity named Asset, so /assets/{id} is a route too
	[Test]
	public async Task A_file_of_the_build_wins_over_a_route_with_parameters()
	{
		await using var app = await Start();

		using var file = await Send(app, "/assets/styles.css", "text/css,*/*;q=0.1");
		using var item = await Send(app, "/assets/1", "application/json");

		(await file.Content.ReadAsStringAsync()).Should().Be("h1{}");
		(await item.Content.ReadAsStringAsync()).Should().Contain("\"name\"");
	}

	[Test]
	public async Task A_literal_route_wins_over_a_file_of_the_build()
	{
		await using var app = await Start();

		using var response = await Send(app, "/app-download.svg");

		(await response.Content.ReadAsStringAsync()).Should().Be("from a route");
	}

	[Test]
	public async Task Under_a_prefix_everything_moves_with_it()
	{
		await using var app = await Start(a => a.RequestPath = "/app");

		using var file = await Send(app, "/app/assets/main-Ab12Cd34.js");
		using var page = await Send(app, "/app/settings", "text/html");
		using var outside = await Send(app, "/settings", "text/html");

		file.StatusCode.Should().Be(HttpStatusCode.OK);
		Cache(file).Should().Be(Immutable);
		page.StatusCode.Should().Be(HttpStatusCode.OK);
		outside.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Behind_a_path_base_files_and_pages_are_found()
	{
		await using var app = await Start(pathBase: "/base");

		using var file = await Send(app, "/base/assets/main-Ab12Cd34.js");
		using var page = await Send(app, "/base/settings", "text/html");
		using var api = await Send(app, "/base/api/nothing", "text/html");

		Cache(file).Should().Be(Immutable);
		page.StatusCode.Should().Be(HttpStatusCode.OK);
		api.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task An_assembly_without_a_frontend_is_named_at_start()
	{
		var start = () => Start(a => a.Assembly = typeof(PlumbBuilder).Assembly);

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("No frontend is embedded in Nullean.Plumb.*PlumbFrontendRoot*");
	}

	[Test]
	public async Task Using_the_files_without_adding_them_says_what_to_call()
	{
		await using var app = WebApplication.CreateBuilder().Build();

		var use = () => app.UseAssets();

		use.Should().Throw<InvalidOperationException>().WithMessage("*AddAssets()*");
	}

	private static async Task<(HttpResponseMessage Response, byte[] Body)> Ask(WebApplication app, string path, string? encodings, HttpMethod? method = null)
	{
		using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
		if (encodings is not null)
			request.Headers.TryAddWithoutValidation("Accept-Encoding", encodings);
		var response = await app.GetTestClient().SendAsync(request);
		return (response, await response.Content.ReadAsByteArrayAsync());
	}

	private static byte[] Inflate(byte[] bytes, string encoding)
	{
		using var input = new MemoryStream(bytes);
		using Stream decoder = encoding == "br"
			? new System.IO.Compression.BrotliStream(input, System.IO.Compression.CompressionMode.Decompress)
			: new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
		using var output = new MemoryStream();
		decoder.CopyTo(output);
		return output.ToArray();
	}

	[Test]
	[Arguments("br", "br")]
	[Arguments("gzip, br", "br")]
	[Arguments("gzip", "gzip")]
	[Arguments("br;q=0, gzip", "gzip")]
	[Arguments("identity", null)]
	[Arguments("deflate", null)]
	[Arguments("br;q=0, gzip;q=0", null)]
	[Arguments(null, null)]
	public async Task A_file_with_a_hash_is_served_compressed_to_a_browser_that_takes_it(string? header, string? expected)
	{
		await using var app = await Start();
		var (plain, original) = await Ask(app, "/assets/main-Ab12Cd34.js", null);

		var (response, body) = await Ask(app, "/assets/main-Ab12Cd34.js", header);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentEncoding.SingleOrDefault().Should().Be(expected);
		plain.Content.Headers.ContentEncoding.Should().BeEmpty();
		(expected is null ? body : Inflate(body, expected)).Should().Equal(original);
		if (expected is not null)
		{
			response.Headers.Vary.Should().Contain("Accept-Encoding");
			Cache(response).Should().Be(Immutable);
			response.Content.Headers.ContentLength.Should().Be(body.Length);
			response.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
		}
	}

	[Test]
	[Arguments("/assets/styles.css")]
	[Arguments("/index.html")]
	public async Task A_file_that_may_change_is_never_kept_compressed(string path)
	{
		await using var app = await Start();

		var (response, _) = await Ask(app, path, "br, gzip");

		response.Content.Headers.ContentEncoding.Should().BeEmpty();
	}

	[Test]
	public async Task A_head_request_gets_the_headers_and_no_body_and_a_range_gets_the_file_as_it_is()
	{
		await using var app = await Start();
		using var ranged = new HttpRequestMessage(HttpMethod.Get, "/assets/main-Ab12Cd34.js");
		ranged.Headers.TryAddWithoutValidation("Accept-Encoding", "br");
		ranged.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 3);

		var (head, body) = await Ask(app, "/assets/main-Ab12Cd34.js", "br", HttpMethod.Head);
		using var partial = await app.GetTestClient().SendAsync(ranged);

		head.Content.Headers.ContentEncoding.Single().Should().Be("br");
		body.Should().BeEmpty();
		partial.Content.Headers.ContentEncoding.Should().BeEmpty();
		partial.StatusCode.Should().Be(HttpStatusCode.PartialContent);
	}

	[Test]
	public async Task Whatever_the_browser_offers_it_gets_what_the_header_allows_and_the_same_bytes()
	{
		await using var app = await Start();
		var (_, original) = await Ask(app, "/assets/main-Ab12Cd34.js", null);
		var token = Gen.OneOf("br", "gzip", "deflate", "identity", "*");
		var quality = Gen.OneOf("", ";q=0", ";q=0.5", ";q=1");

		await Gen
			.Select(token, quality)
			.List[0, 4]
			.SampleAsync(
				async items =>
				{
					var header = string.Join(", ", items.Select(i => i.Item1 + i.Item2));
					var takes = (string name) => items.Any(i => i.Item1 == name && i.Item2 != ";q=0") && items.All(i => i.Item1 != name || i.Item2 != ";q=0");
					var expected = takes("br") ? "br" : takes("gzip") ? "gzip" : null;

					var (response, body) = await Ask(app, "/assets/main-Ab12Cd34.js", header.Length == 0 ? null : header);

					response.Content.Headers.ContentEncoding.SingleOrDefault().Should().Be(expected);
					(expected is null ? body : Inflate(body, expected)).Should().Equal(original);
				},
				iter: 150
			);
	}
}
