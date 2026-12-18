using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>Prompts an app offers an MCP client.</summary>
public sealed class McpPromptTests
{
	private static Task<PlumbHost> Start(bool prompts = true) =>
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
				if (!prompts)
					return;
				_ = o.Prompt(
					"summarize",
					"Summarize a widget.",
					[new McpPromptArgument("id", "The widget's id."), new McpPromptArgument("tone", "How to say it.", false)],
					a => $"Summarize widget {a["id"]}{(a.TryGetValue("tone", out var tone) ? $" in a {tone} tone" : "")}."
				);
				_ = o.Prompt("hello", "Says hello.", () => "Hello.");
			});
		});

	private static async Task<JsonNode> Rpc(PlumbHost host, string method, string? parameters = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
		{
			Content = new StringContent(
				$$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"{{(parameters is null ? "" : $",\"params\":{parameters}")}}}""",
				Encoding.UTF8,
				"application/json"
			)
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
	}

	[Test]
	public async Task The_server_says_it_has_prompts_only_when_it_has_some()
	{
		await using var with = await Start();
		await using var without = await Start(prompts: false);

		var has = await Rpc(with, "initialize", """{"protocolVersion":"2025-06-18"}""");
		var hasNot = await Rpc(without, "initialize", """{"protocolVersion":"2025-06-18"}""");
		var listed = await Rpc(without, "prompts/list");

		has["result"]!["capabilities"]!["prompts"].Should().NotBeNull();
		hasNot["result"]!["capabilities"]!["prompts"].Should().BeNull();
		listed["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
	}

	[Test]
	public async Task Prompts_are_listed_with_their_arguments()
	{
		await using var host = await Start();

		var listed = (await Rpc(host, "prompts/list"))["result"]!["prompts"]!.AsArray();

		listed.Select(p => p!["name"]!.ToString()).Should().Equal("summarize", "hello");
		var arguments = listed[0]!["arguments"]!.AsArray();
		arguments.Select(a => (a!["name"]!.ToString(), a["required"]!.GetValue<bool>())).Should().Equal(("id", true), ("tone", false));
		listed[1]!["arguments"]!.AsArray().Should().BeEmpty();
	}

	[Test]
	public async Task A_prompt_is_a_user_message_made_from_the_arguments()
	{
		await using var host = await Start();

		var one = (await Rpc(host, "prompts/get", """{"name":"summarize","arguments":{"id":"7","tone":"dry"}}"""))["result"]!;
		var two = (await Rpc(host, "prompts/get", """{"name":"hello"}"""))["result"]!;

		one["messages"]![0]!["role"]!.ToString().Should().Be("user");
		one["messages"]![0]!["content"]!["text"]!.ToString().Should().Be("Summarize widget 7 in a dry tone.");
		two["messages"]![0]!["content"]!["text"]!.ToString().Should().Be("Hello.");
	}

	[Test]
	public async Task A_missing_required_argument_and_an_unknown_prompt_are_invalid_params()
	{
		await using var host = await Start();

		var missing = await Rpc(host, "prompts/get", """{"name":"summarize","arguments":{"tone":"dry"}}""");
		var none = await Rpc(host, "prompts/get", """{"name":"summarize"}""");
		var unknown = await Rpc(host, "prompts/get", """{"name":"nope"}""");
		var odd = await Rpc(host, "prompts/get", """{"name":5}""");

		foreach (var answer in new[] { missing, none, unknown, odd })
			answer["error"]!["code"]!.GetValue<int>().Should().Be(-32602);
		missing["error"]!["message"]!.ToString().Should().Contain("'id'");
	}

	[Test]
	public async Task Whatever_the_arguments_are_a_prompt_is_a_message_or_an_error_and_never_a_failure()
	{
		await using var host = await Start();

		await Gen
			.String
			.Array[0, 3]
			.SampleAsync(
				async values =>
				{
					var arguments = new JsonObject();
					for (var i = 0; i < values.Length; i++)
						arguments[i % 2 == 0 ? "id" : "tone"] = values[i];
					var answer = await Rpc(host, "prompts/get", new JsonObject { ["name"] = "summarize", ["arguments"] = arguments }.ToJsonString());
					(answer["result"] is not null ^ answer["error"] is not null).Should().BeTrue();
					if (answer["result"] is { } result)
						result["messages"]![0]!["content"]!["text"]!.ToString().Should().Contain($"widget {arguments["id"]!.GetValue<string>()}");
				},
				iter: 40
			);
	}
}
