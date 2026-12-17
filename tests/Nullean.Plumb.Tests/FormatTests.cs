using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary><c>/widgets/1.json</c>, <c>/widgets.html</c> and <c>?format=json</c> choose the representation the way Accept does.</summary>
public sealed class FormatTests
{
	private static async Task<Host> Start(bool formats = true)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var plumb = builder.Services.AddModules().AddJson().AddHtml();
		if (formats)
			_ = plumb.WithFormatsInTheAddress();
		var app = builder.Build();
		_ = app.MapGet("/echo/{**rest}", (HttpContext context) => $"{context.Request.Path}|{context.Request.Headers.Accept}");
		app.MapModules();
		await app.StartAsync();
		return new Host(app);
	}

	[Test]
	[Arguments("/widgets/1.json", "*/*", "application/json")]
	[Arguments("/widgets/1.json", "text/html", "application/json")]
	[Arguments("/widgets/1.html", "application/json", "text/html")]
	[Arguments("/widgets/1.JSON", "text/html", "application/json")]
	[Arguments("/widgets/1?format=json", "text/html", "application/json")]
	[Arguments("/widgets/1?format=.html", "application/json", "text/html")]
	[Arguments("/widgets.json", "text/html", "application/json")]
	public async Task The_address_beats_Accept(string path, string accept, string answered)
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, path, accept);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.Should().Be(answered);
	}

	[Test]
	public async Task An_unknown_format_is_a_406_that_names_the_ones_there_are()
	{
		await using var host = await Start();

		using var response = await host.Send(HttpMethod.Get, "/widgets/1?format=yaml", "application/json");

		response.StatusCode.Should().Be(HttpStatusCode.NotAcceptable);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await response.Content.ReadAsStringAsync()).Should().Contain("json").And.Contain("html");
	}

	[Test]
	public async Task Nothing_changes_unless_asked_for()
	{
		await using var host = await Start(formats: false);

		using var suffix = await host.Send(HttpMethod.Get, "/widgets/1.json", "application/json");
		using var query = await host.Send(HttpMethod.Get, "/echo/x?format=yaml", "application/json");

		suffix.StatusCode.Should().Be(HttpStatusCode.NotFound);
		query.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task Whatever_the_path_only_a_known_extension_on_the_last_segment_is_taken()
	{
		await using var host = await Start();
		var segment = Gen.String["abc-_"].Where(s => s.Length > 0);
		var extension = Gen.OneOf(Gen.Const("json"), Gen.Const("html"), Gen.Const("JSON"), Gen.Const("xml"), Gen.Const("md"), Gen.Const(""));
		var failures = new List<string>();
		foreach (var (parent, name, ext) in Enumerable.Range(0, 60).Select(_ => Gen.Select(segment, segment, extension).Single()))
		{
			var path = $"/echo/{parent}/{name}{(ext.Length == 0 ? "" : "." + ext)}";
			using var response = await host.Client.GetAsync(path);
			var (seen, accept) = (await response.Content.ReadAsStringAsync()) is var body && body.Split('|') is [var p, var a] ? (p, a) : (body, "?");
			var known = ext.ToLowerInvariant() is "json" or "html";
			var expectedPath = known ? path[..path.LastIndexOf('.')] : path;
			if (seen != expectedPath || known != (accept.Length > 0))
				failures.Add($"{path} -> {seen} [{accept}]");
		}

		failures.Should().BeEmpty();
	}
}
