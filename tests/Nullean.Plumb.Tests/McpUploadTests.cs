using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>An upload of a module as an MCP tool: a file an agent sends as base64.</summary>
public sealed class McpUploadTests
{
	private static Task<PlumbHost> Start(int? max = null) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson();
		}, app =>
		{
			app.MapModules();
			_ = app.MapMcp("/mcp", o =>
			{
				_ = o.IncludeAll();
				if (max is { } limit)
					o.MaxDownloadBytes = limit;
			});
		});

	private static async Task<JsonNode> Rpc(PlumbHost host, string body)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
	}

	private static Task<JsonNode> Call(PlumbHost host, string tool, string arguments) =>
		Rpc(host, $$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""");

	private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

	[Test]
	public async Task An_upload_is_a_tool_that_takes_the_file_as_base64_and_the_module_receives_it()
	{
		await using var host = await Start();

		var listed = (await Rpc(host, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))["tools"]!.AsArray().Select(t => t!).ToList();
		var result = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64("hello, tool")}}","contentType":"text/plain"}""");

		listed.Select(t => t["name"]!.ToString()).Should().Contain(["assets_raw", "assets_files"]);
		var schema = listed.Single(t => t["name"]!.ToString() == "assets_raw")["inputSchema"]!;
		schema["properties"]!["content"].Should().NotBeNull();
		schema["required"]!.AsArray().Select(r => r!.ToString()).Should().BeEquivalentTo(["id", "content"]);
		result["isError"].Should().BeNull();
		host.Service<AssetStore>().Received.Should().Contain(("raw", "hello, tool"));
	}

	[Test]
	public async Task The_files_type_and_length_reach_the_module_and_the_type_defaults_to_bytes()
	{
		await using var host = await Start();

		_ = await Call(host, "assets_typed", $$"""{"id":"1","content":"{{Base64("abc")}}","contentType":"text/csv"}""");
		_ = await Call(host, "assets_typed", $$"""{"id":"1","content":"{{Base64("abcd")}}"}""");

		host.Service<AssetStore>().Received.Should().Equal([("typed", "text/csv|3"), ("typed", "application/octet-stream|4")]);
	}

	[Test]
	public async Task A_file_that_is_not_base64_or_is_missing_or_too_large_is_a_tool_error_and_nothing_is_received()
	{
		await using var host = await Start(max: 8);

		var notBase64 = await Call(host, "assets_raw", """{"id":"1","content":"***"}""");
		var missing = await Call(host, "assets_raw", """{"id":"1"}""");
		var large = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64("0123456789")}}"}""");
		var edge = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64("012345678")}}"}""");
		var fits = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64("01234567")}}"}""");

		notBase64["isError"]!.GetValue<bool>().Should().BeTrue();
		missing["isError"]!.GetValue<bool>().Should().BeTrue();
		large["isError"]!.GetValue<bool>().Should().BeTrue();
		large["content"]![0]!["text"]!.ToString().Should().Contain("8 bytes");
		edge["isError"]!.GetValue<bool>().Should().BeTrue();
		fits["isError"].Should().BeNull();
		host.Service<AssetStore>().Received.Should().Equal([("raw", "01234567")]);
	}

	[Test]
	public async Task The_uploads_own_limit_still_applies()
	{
		await using var host = await Start();

		var overItsLimit = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64(new string('x', 200))}}"}""");

		overItsLimit["isError"]!.GetValue<bool>().Should().BeTrue();
		host.Service<AssetStore>().Received.Should().BeEmpty();
	}

	[Test]
	public async Task Whatever_the_content_an_upload_is_a_result_and_never_a_failure_of_the_server()
	{
		await using var host = await Start();

		await Gen.String.SampleAsync(
			async text =>
			{
				var json = new JsonObject { ["id"] = "1", ["content"] = text, ["contentType"] = text };
				var result = await Call(host, "assets_raw", json.ToJsonString());

				result.Should().NotBeNull();
				(result["isError"] is null || result["isError"]!.GetValue<bool>()).Should().BeTrue();
			},
			iter: 100,
			threads: 1
		);
	}

	[Test]
	public async Task Any_bytes_sent_as_base64_arrive_as_they_were_sent()
	{
		await using var host = await Start();

		await Gen.String[Gen.Char["abc XYZ09é<>\""], 0, 30].SampleAsync(
			async text =>
			{
				host.Service<AssetStore>().Received.Clear();
				var result = await Call(host, "assets_raw", $$"""{"id":"1","content":"{{Base64(text)}}"}""");

				result["isError"].Should().BeNull();
				host.Service<AssetStore>().Received.Should().Equal([("raw", text)]);
			},
			iter: 80,
			threads: 1
		);
	}
}
