using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A download of a module as an MCP tool: a file an agent can take.</summary>
public sealed class McpDownloadTests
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

	private static async Task<JsonNode> Call(PlumbHost host, string tool, string arguments)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
		{
			Content = new StringContent(
				$$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""",
				Encoding.UTF8,
				"application/json"
			)
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!;
	}

	[Test]
	public async Task A_download_is_a_tool_that_gives_text_as_text()
	{
		await using var host = await Start();

		var tools = await ToolNames(host);
		var result = await Call(host, "assets_content", """{"id":"1"}""");

		tools.Should().Contain(["assets_content", "assets_piped", "assets_blob"]);
		result["isError"].Should().BeNull();
		result["content"]![0]!["type"]!.ToString().Should().Be("text");
		result["content"]![0]!["text"]!.ToString().Should().Be("0123456789");
		(await Call(host, "assets_piped", """{"id":"1"}"""))["content"]![0]!["text"]!.ToString().Should().Be("piped");
	}

	[Test]
	public async Task Anything_that_is_not_text_is_a_blob_with_its_type()
	{
		await using var host = await Start();

		var resource = (await Call(host, "assets_blob", """{"id":"1"}"""))["content"]![0]!["resource"]!;

		resource["mimeType"]!.ToString().Should().Be("application/octet-stream");
		Convert.FromBase64String(resource["blob"]!.ToString()).Should().Equal(0xff, 0x00, 0x01);
	}

	[Test]
	public async Task A_file_over_the_limit_is_a_tool_error_and_one_within_it_is_not()
	{
		await using var host = await Start(max: 5);

		var big = await Call(host, "assets_content", """{"id":"1"}""");
		var small = await Call(host, "assets_piped", """{"id":"1"}""");

		big["isError"]!.GetValue<bool>().Should().BeTrue();
		big["content"]![0]!["text"]!.ToString().Should().Contain("5 bytes");
		small["isError"].Should().BeNull();
	}

	[Test]
	public async Task The_limit_is_the_most_a_file_may_be_and_one_byte_more_is_refused()
	{
		await using var exact = await Start(max: 10);
		await using var under = await Start(max: 9);

		var fits = await Call(exact, "assets_content", """{"id":"1"}""");
		var over = await Call(under, "assets_content", """{"id":"1"}""");

		fits["isError"].Should().BeNull();
		over["isError"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public async Task A_file_that_is_not_there_is_a_tool_error()
	{
		await using var host = await Start();

		var result = await Call(host, "assets_content", """{"id":"2"}""");

		result["isError"]!.GetValue<bool>().Should().BeTrue();
	}

	[Test]
	public async Task Whatever_the_id_a_download_is_a_file_or_an_error_and_never_a_failure()
	{
		await using var host = await Start();

		await Gen.String.SampleAsync(
			async id =>
			{
				var result = await Call(host, "assets_content", new JsonObject { ["id"] = id }.ToJsonString());
				(result["isError"]?.GetValue<bool>() ?? false).Should().Be(id != "1");
			},
			iter: 60
		);
	}

	private static async Task<List<string>> ToolNames(PlumbHost host)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.ToString())];
	}
}
