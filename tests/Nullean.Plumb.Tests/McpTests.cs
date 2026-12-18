using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>The modules as tools an agent calls over MCP, by the same code as their routes.</summary>
public sealed class McpTests
{
	private static Task<PlumbHost> Start(Action<McpOptions>? configure = null) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson();
		}, app =>
		{
			app.UseAuthentication();
			app.UseAuthorization();
			app.MapModules();
			_ = app.MapMcp("/mcp", configure ?? (o => o.IncludeAll()));
		});

	private static async Task<(HttpResponseMessage Response, JsonNode? Body)> Post(PlumbHost host, string body, params (string, string)[] headers)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
		request.Headers.Accept.ParseAdd("application/json, text/event-stream");
		foreach (var (name, value) in headers)
			request.Headers.Add(name, value);
		var response = await host.Client.SendAsync(request);
		var text = await response.Content.ReadAsStringAsync();
		return (response, text.Length == 0 ? null : JsonNode.Parse(text));
	}

	private static Task<(HttpResponseMessage Response, JsonNode? Body)> Rpc(
		PlumbHost host,
		string method,
		string? parameters = null,
		params (string, string)[] headers
	) => Post(host, $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"{{(parameters is null ? "" : $",\"params\":{parameters}")}}}""", headers);

	private static async Task<JsonNode> Call(PlumbHost host, string tool, string arguments, params (string, string)[] headers) =>
		(await Rpc(host, "tools/call", $$"""{"name":"{{tool}}","arguments":{{arguments}}}""", headers)).Body!["result"]!;

	[Test]
	public async Task A_string_that_is_not_text_is_an_error_answer_and_never_a_500()
	{
		await using var host = await Start();

		foreach (var body in new[]
		{
			"""{"jsonrpc":"2.0","id":1,"method":"\ud800"}""",
			"""{"jsonrpc":"2.0","id":"\ud800","method":"tools/list"}""",
			"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"\ud800","arguments":{}}}""",
			"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"widgets_create","arguments":{"name":"\ud800","quantity":1}}}""",
			"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"widgets_get","arguments":{"id":"\ud800"}}}"""
		})
		{
			var (response, _) = await Post(host, body);

			((int)response.StatusCode).Should().BeLessThan(500, body);
		}
	}

	[Test]
	public async Task A_client_introduces_itself_and_is_told_what_the_server_offers()
	{
		await using var host = await Start(o =>
		{
			o.IncludeAll();
			o.ServerName = "shop";
			o.Instructions = "Widgets are the stock.";
		});

		var (_, body) = await Rpc(host, "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}""");

		var result = body!["result"]!;
		result["protocolVersion"]!.ToString().Should().Be("2025-06-18");
		result["serverInfo"]!["name"]!.ToString().Should().Be("shop");
		result["capabilities"]!["tools"].Should().NotBeNull();
		result["instructions"]!.ToString().Should().Be("Widgets are the stock.");
		(await Rpc(host, "initialize", """{"protocolVersion":"1999-01-01"}""")).Body!["result"]!["protocolVersion"]!.ToString().Should().Be("2025-06-18");
	}

	[Test]
	public async Task The_tools_are_the_operations_of_the_modules_that_were_chosen_with_the_schema_of_the_entity()
	{
		await using var host = await Start(o => o.Include<WidgetsModule>());

		var (_, body) = await Rpc(host, "tools/list");

		var tools = body!["result"]!["tools"]!.AsArray();
		var names = tools.Select(t => t!["name"]!.ToString()).ToList();
		names.Should().Contain(["widgets_list", "widgets_get", "widgets_create", "widgets_update", "widgets_take", "widgets_touch"]);
		names.Should().NotContain(n => n.StartsWith("memos", StringComparison.Ordinal));
		names.Should().NotContain(n => n.Contains("new", StringComparison.Ordinal) || n.Contains("edit", StringComparison.Ordinal));
		var create = tools.Single(t => t!["name"]!.ToString() == "widgets_create")!["inputSchema"]!;
		create["properties"]!["body"]!["properties"]!["name"].Should().NotBeNull();
		create["required"]!.AsArray().Select(r => r!.ToString()).Should().Contain("body");
		var get = tools.Single(t => t!["name"]!.ToString() == "widgets_get")!["inputSchema"]!;
		get["required"]!.AsArray().Select(r => r!.ToString()).Should().Equal("id");
	}

	[Test]
	public async Task A_call_is_the_modules_own_request_so_what_it_makes_is_there_for_the_routes_too()
	{
		await using var host = await Start();

		var created = await Call(host, "widgets_create", """{"body":{"name":"Cog","quantity":3}}""");
		var id = created["structuredContent"]!["id"]!.GetValue<int>();
		var read = await Call(host, "widgets_get", $$"""{"id":"{{id}}"}""");
		var viaRoute = await (await host.SendAsync(HttpMethod.Get, $"/widgets/{id}")).Content.ReadAsStringAsync();

		created["isError"].Should().BeNull();
		read["structuredContent"]!["name"]!.ToString().Should().Be("Cog");
		JsonNode.DeepEquals(JsonNode.Parse(viaRoute), read["structuredContent"]).Should().BeTrue();
	}

	[Test]
	public async Task A_refusal_comes_back_as_a_tool_error_with_the_problem_an_agent_can_act_on()
	{
		await using var host = await Start();

		var invalid = await Call(host, "widgets_create", """{"body":{"name":"","quantity":-5}}""");
		var missing = await Call(host, "widgets_get", """{"id":"999999"}""");
		var noId = await Call(host, "widgets_get", "{}");

		invalid["isError"]!.GetValue<bool>().Should().BeTrue();
		invalid["content"]![0]!["text"]!.ToString().Should().Contain("A widget needs a name.");
		missing["isError"]!.GetValue<bool>().Should().BeTrue();
		noId["isError"]!.GetValue<bool>().Should().BeTrue();
		noId["content"]![0]!["text"]!.ToString().Should().Contain("'id' is needed");
	}

	[Test]
	public async Task An_action_that_takes_a_record_is_a_tool_with_the_schema_of_that_record()
	{
		await using var host = await Start(o => o.Include<DraftsModule>());

		var tools = (await Rpc(host, "tools/list")).Body!["result"]!["tools"]!.AsArray();
		var retitle = tools.Single(t => t!["name"]!.ToString() == "drafts_retitle")!["inputSchema"]!;
		var done = await Call(host, "drafts_retitle", """{"id":"1","body":{"title":"Renamed"}}""");
		var invalid = await Call(host, "drafts_retitle", """{"id":"1","body":{"title":""}}""");
		var viaRoute = await (await host.SendAsync(HttpMethod.Get, "/drafts/1")).Content.ReadAsStringAsync();

		retitle["properties"]!["body"]!["properties"]!["title"].Should().NotBeNull();
		retitle["required"]!.AsArray().Select(r => r!.ToString()).Should().Contain(["id", "body"]);
		done["isError"].Should().BeNull();
		invalid["isError"]!.GetValue<bool>().Should().BeTrue();
		invalid["content"]![0]!["text"]!.ToString().Should().Contain("A draft needs a title.");
		viaRoute.Should().Contain("Renamed");
	}

	[Test]
	public async Task An_action_without_input_is_a_tool()
	{
		await using var host = await Start();

		var done = await Call(host, "widgets_touch", """{"id":"1"}""");

		done["isError"].Should().BeNull();
		done["content"]![0]!["text"]!.ToString().Should().NotBeEmpty();
	}

	[Test]
	public async Task A_tool_behind_a_policy_is_not_listed_and_not_callable_for_someone_who_may_not_use_it()
	{
		await using var host = await Start();

		var anonymous = (await Rpc(host, "tools/list")).Body!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.ToString()).ToList();
		var signedIn = (await Rpc(host, "tools/list", null, ("X-User", "ada"))).Body!["result"]!["tools"]!
			.AsArray()
			.Select(t => t!["name"]!.ToString())
			.ToList();
		var refused = await Call(host, "memos_purge", """{"id":"1"}""");
		var allowed = await Call(host, "memos_purge", """{"id":"1"}""", ("X-User", "ada"));

		anonymous.Should().NotContain("memos_purge");
		signedIn.Should().Contain("memos_purge");
		refused["isError"]!.GetValue<bool>().Should().BeTrue();
		refused["content"]![0]!["text"]!.ToString().Should().Contain("may not");
		allowed["isError"].Should().BeNull();
	}

	private static async Task<JsonNode?> Read(PlumbHost host, string uri, params (string, string)[] headers) =>
		(await Rpc(host, "resources/read", $$"""{"uri":"{{uri}}"}""", headers)).Body;

	[Test]
	public async Task An_id_with_a_NUL_in_it_is_a_refusal_for_a_tool_and_a_resource()
	{
		await using var host = await Start();

		var tool = await Call(host, "widgets_get", """{"id":"\u0000"}""");
		var resource = await Read(host, "plumb://widgets/%00");

		tool["isError"]!.GetValue<bool>().Should().BeTrue();
		resource!["error"]!["code"]!.GetValue<int>().Should().Be(-32002);
	}

	[Test]
	public async Task The_server_says_it_has_resources()
	{
		await using var host = await Start();

		var (_, body) = await Rpc(host, "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}""");

		body!["result"]!["capabilities"]!["resources"].Should().NotBeNull();
	}

	[Test]
	public async Task A_list_is_a_resource_and_an_item_is_a_template_read_by_the_modules_own_routes()
	{
		await using var host = await Start(o => o.Include<WidgetsModule>());
		var made = await Call(host, "widgets_create", """{"body":{"name":"Cog","quantity":3}}""");
		var id = made["structuredContent"]!["id"]!.GetValue<int>();

		var listed = (await Rpc(host, "resources/list")).Body!["result"]!["resources"]!.AsArray();
		var templates = (await Rpc(host, "resources/templates/list")).Body!["result"]!["resourceTemplates"]!.AsArray();
		var one = (await Read(host, $"plumb://widgets/{id}"))!["result"]!["contents"]![0]!;
		var all = (await Read(host, "plumb://widgets"))!["result"]!["contents"]![0]!;

		listed.Select(r => r!["uri"]!.ToString()).Should().Equal("plumb://widgets");
		templates.Select(r => r!["uriTemplate"]!.ToString()).Should().Equal("plumb://widgets/{id}");
		one["mimeType"]!.ToString().Should().Be("application/json");
		JsonNode.Parse(one["text"]!.ToString())!["name"]!.ToString().Should().Be("Cog");
		JsonNode
			.DeepEquals(
				JsonNode.Parse(one["text"]!.ToString()),
				JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, $"/widgets/{id}")).Content.ReadAsStringAsync())
			)
			.Should()
			.BeTrue();
		JsonNode.Parse(all["text"]!.ToString())!.ToJsonString().Should().Contain("Cog");
	}

	[Test]
	public async Task What_is_not_there_and_what_may_not_be_seen_are_the_same_not_found_and_only_what_was_included_is_offered()
	{
		await using var host = await Start(o => o.Include<WidgetsModule>().Include<StrongboxesModule>());

		var missing = await Read(host, "plumb://widgets/999999");
		var notIncluded = await Read(host, "plumb://memos/1");
		var hidden = await Read(host, "plumb://locked");
		var allowed = await Read(host, "plumb://locked", ("X-User", "ada"));
		var listed = (await Rpc(host, "resources/list")).Body!["result"]!["resources"]!.AsArray().Select(r => r!["uri"]!.ToString()).ToList();
		var listedSignedIn = (await Rpc(host, "resources/list", null, ("X-User", "ada"))).Body!["result"]!["resources"]!
			.AsArray()
			.Select(r => r!["uri"]!.ToString())
			.ToList();

		foreach (var answer in new[] { missing, notIncluded, hidden })
		{
			answer!["error"]!["code"]!.GetValue<int>().Should().Be(-32002);
			answer["error"]!["message"]!.ToString().Should().Be("Resource not found.");
		}
		allowed!["result"].Should().NotBeNull();
		listed.Should().Equal("plumb://widgets");
		listedSignedIn.Should().Contain("plumb://locked");
	}

	[Test]
	public async Task Whatever_the_uri_is_a_read_is_a_result_or_a_protocol_error_and_never_a_failure_of_the_server()
	{
		await using var host = await Start();

		await Gen.String["abc/:%.\\ 0\"<>"].SampleAsync(
			async tail =>
			{
				foreach (var uri in new[] { $"plumb://{tail}", $"plumb://widgets/{tail}", tail, $"plumb://widgets/{tail}/{tail}" })
				{
					var (response, body) = await Post(
						host,
						new JsonObject
						{
							["jsonrpc"] = "2.0",
							["id"] = 1,
							["method"] = "resources/read",
							["params"] = new JsonObject { ["uri"] = uri }
						}.ToJsonString()
					);

					response.StatusCode.Should().Be(HttpStatusCode.OK);
					(body!["result"] is not null || body["error"] is not null).Should().BeTrue();
				}
			},
			iter: 80
		);
		var (r, b) = await Post(host, """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{}}""");
		var (r2, b2) = await Post(host, """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":5}}""");

		r.StatusCode.Should().Be(HttpStatusCode.OK);
		b!["error"]!["code"]!.GetValue<int>().Should().Be(-32602);
		b2!["error"]!["code"]!.GetValue<int>().Should().Be(-32602);
		r2.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_page_on_another_site_cannot_drive_the_server()
	{
		await using var host = await Start();

		var foreign = await Post(host, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", ("Origin", "https://evil.example"));
		var own = await Post(host, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", ("Origin", "http://localhost"));

		foreign.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
		own.Response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task An_origin_the_app_names_is_allowed()
	{
		await using var host = await Start(o =>
		{
			o.IncludeAll();
			_ = o.AllowedOrigins.Add("https://agent.example");
		});

		var named = await Post(host, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", ("Origin", "https://agent.example"));

		named.Response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task What_is_not_a_request_is_answered_as_the_protocol_says()
	{
		await using var host = await Start();

		var notification = await Post(host, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
		var unknown = await Rpc(host, "no/such");
		var broken = await Post(host, "{\"jsonrpc\"");
		var batch = await Post(host, """[{"jsonrpc":"2.0","id":1,"method":"ping"}]""");
		var tool = await Rpc(host, "tools/call", """{"name":"nothing_here"}""");
		using var get = await host.SendAsync(HttpMethod.Get, "/mcp");

		notification.Response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		unknown.Body!["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
		broken.Body!["error"]!["code"]!.GetValue<int>().Should().Be(-32700);
		batch.Body!["error"]!["code"]!.GetValue<int>().Should().Be(-32600);
		tool.Body!["error"]!["code"]!.GetValue<int>().Should().Be(-32602);
		get.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	public async Task A_server_that_is_asked_for_nothing_offers_nothing()
	{
		await using var host = await Start(_ =>
		{ });

		var (_, body) = await Rpc(host, "tools/list");

		body!["result"]!["tools"]!.AsArray().Should().BeEmpty();
	}

	[Test]
	public async Task A_tool_that_throws_is_a_tool_error_that_does_not_say_how()
	{
		await using var host = await Start();

		var failed = await Call(host, "widgets_take", """{"id":"424242"}""");

		failed["isError"]!.GetValue<bool>().Should().BeTrue();
		failed["content"]![0]!["text"]!.ToString().Should().Be("The tool failed.");
	}

	[Test]
	public async Task Whatever_the_arguments_are_the_answer_is_a_result_or_an_error_and_never_a_failure_of_the_server()
	{
		await using var host = await Start();
		var scalar = Gen.OneOf(
			Gen.Const("null"),
			Gen.Const("true"),
			Gen.Const("-1"),
			Gen.Const("1e999"),
			Gen.Const("\"\""),
			Gen.Const("\"abc\""),
			Gen.Const("\"1; DROP\""),
			Gen.Const("[]"),
			Gen.Const("{}"),
			Gen.Const("[1,[2]]"),
			Gen.Const("{\"name\":5}"),
			Gen.Const("{\"name\":\"x\",\"quantity\":\"many\"}")
		);
		var tool = Gen.OneOf("widgets_list", "widgets_get", "widgets_create", "widgets_update", "widgets_take", "widgets_touch", "memos_purge", "nothing");

		await Gen.Select(tool, scalar, scalar, scalar).SampleAsync(
			async t =>
			{
				var (response, body) = await Post(
					host,
					$"{{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{{\"name\":\"{t.Item1}\",\"arguments\":{{\"id\":{t.Item2},\"body\":{t.Item3},\"query\":{t.Item4}}}}}}}"
				);

				response.StatusCode.Should().Be(HttpStatusCode.OK);
				(body!["result"] is not null || body["error"] is not null).Should().BeTrue();
			},
			iter: 60
		);
	}
}
