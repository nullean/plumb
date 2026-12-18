using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A client that subscribes to a resource over MCP and is told when a write changes it.</summary>
public sealed class McpSubscriptionTests
{
	private static Task<PlumbHost> Start(bool subscriptions = true, bool tenants = false) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			var plumb = builder.Services.AddModules().AddJson();
			if (tenants)
				_ = plumb.WithTenants(TenantFrom.Header("X-Tenant"));
		}, app =>
		{
			app.MapModules();
			_ = app.MapMcp("/mcp", o =>
			{
				_ = o.IncludeAll();
				if (subscriptions)
					_ = o.Subscriptions();
			});
		});

	private static async Task<(HttpResponseMessage Response, JsonNode? Body)> Rpc(
		PlumbHost host,
		string method,
		string? parameters,
		string? session,
		string? tenant = null
	)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
		{
			Content = new StringContent(
				$$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"{{(parameters is null ? "" : $",\"params\":{parameters}")}}}""",
				Encoding.UTF8,
				"application/json"
			)
		};
		request.Headers.Accept.ParseAdd("application/json, text/event-stream");
		if (session is not null)
			request.Headers.Add("Mcp-Session-Id", session);
		if (tenant is not null)
			request.Headers.Add("X-Tenant", tenant);
		var response = await host.Client.SendAsync(request);
		var text = await response.Content.ReadAsStringAsync();
		return (response, text.Length == 0 ? null : JsonNode.Parse(text));
	}

	private static async Task<string> Initialize(PlumbHost host)
	{
		var (response, _) = await Rpc(host, "initialize", """{"protocolVersion":"2025-06-18"}""", null);
		return response.Headers.GetValues("Mcp-Session-Id").Single();
	}

	private static async Task<JsonNode?> Subscribe(PlumbHost host, string session, string uri, string? tenant = null) =>
		(await Rpc(host, "resources/subscribe", $$"""{"uri":"{{uri}}"}""", session, tenant)).Body;

	private static async Task Tool(PlumbHost host, string tool, string arguments, string session, string? tenant = null)
	{
		var (_, body) = await Rpc(host, "tools/call", $$"""{"name":"{{tool}}","arguments":{{arguments}}}""", session, tenant);
		body!["result"]!["isError"].Should().BeNull();
	}

	private sealed class Stream(HttpResponseMessage response, StreamReader reader, CancellationTokenSource stop) : IDisposable
	{
		public async Task<string?> Next()
		{
			while (await reader.ReadLineAsync(stop.Token) is { } line)
			{
				if (line.StartsWith("data:", StringComparison.Ordinal))
					return line["data:".Length..].Trim();
			}
			return null;
		}

		public void Dispose()
		{
			reader.Dispose();
			response.Dispose();
			stop.Dispose();
		}
	}

	private static async Task<Stream> Open(PlumbHost host, string session)
	{
		var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var request = new HttpRequestMessage(HttpMethod.Get, "/mcp");
		request.Headers.Accept.ParseAdd("text/event-stream");
		request.Headers.Add("Mcp-Session-Id", session);
		var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
		return new Stream(response, new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token)), stop);
	}

	[Test]
	public async Task A_server_that_does_not_ask_for_subscriptions_says_so_and_keeps_no_session()
	{
		await using var host = await Start(subscriptions: false);

		var (response, body) = await Rpc(host, "initialize", """{"protocolVersion":"2025-06-18"}""", null);
		var (_, subscribed) = await Rpc(host, "resources/subscribe", """{"uri":"plumb://widgets"}""", null);

		body!["result"]!["capabilities"]!["resources"]!["subscribe"]!.GetValue<bool>().Should().BeFalse();
		response.Headers.Contains("Mcp-Session-Id").Should().BeFalse();
		subscribed!["error"]!["code"]!.GetValue<int>().Should().Be(-32601);
	}

	[Test]
	public async Task Initializing_opens_a_session_and_says_a_resource_can_be_subscribed_to()
	{
		await using var host = await Start();

		var (response, body) = await Rpc(host, "initialize", """{"protocolVersion":"2025-06-18"}""", null);

		body!["result"]!["capabilities"]!["resources"]!["subscribe"]!.GetValue<bool>().Should().BeTrue();
		response.Headers.GetValues("Mcp-Session-Id").Single().Should().NotBeNullOrEmpty();
	}

	[Test]
	public async Task A_subscription_needs_a_session_and_a_session_that_is_not_known_is_a_404()
	{
		await using var host = await Start();

		var without = await Subscribe(host, null!, "plumb://widgets");
		var (unknown, _) = await Rpc(host, "resources/subscribe", """{"uri":"plumb://widgets"}""", "nope");

		without!["error"]!["code"]!.GetValue<int>().Should().Be(-32602);
		unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task What_is_not_a_resource_is_not_found_and_so_is_an_address_that_has_none()
	{
		await using var host = await Start();
		var session = await Initialize(host);

		foreach (var uri in new[] { "plumb://nothing", "plumb://widgets/", "plumb://widgets/1/2", "http://widgets" })
			(await Subscribe(host, session, uri))!["error"]!["code"]!.GetValue<int>().Should().Be(-32002, uri);
	}

	[Test]
	public async Task A_write_tells_the_subscriber_of_the_item_and_of_the_list_and_nobody_else()
	{
		await using var host = await Start();
		var session = await Initialize(host);
		await Tool(host, "widgets_create", """{"body":{"name":"gear","quantity":1}}""", session);
		await Tool(host, "widgets_create", """{"body":{"name":"cog","quantity":1}}""", session);
		(await Subscribe(host, session, "plumb://widgets/1"))!["result"].Should().NotBeNull();
		(await Subscribe(host, session, "plumb://widgets"))!["result"].Should().NotBeNull();
		using var stream = await Open(host, session);

		await Tool(host, "widgets_update", """{"id":"2","body":{"id":2,"name":"changed","quantity":2}}""", session);
		await Tool(host, "widgets_update", """{"id":"1","body":{"id":1,"name":"changed","quantity":2}}""", session);

		var notices = new List<string?> { await stream.Next(), await stream.Next(), await stream.Next() };
		notices
			.Select(n => JsonNode.Parse(n!)!["params"]!["uri"]!.GetValue<string>())
			.Should()
			.BeEquivalentTo(["plumb://widgets", "plumb://widgets", "plumb://widgets/1"]);
		JsonNode.Parse(notices[0]!)!["method"]!.GetValue<string>().Should().Be("notifications/resources/updated");
	}

	[Test]
	public async Task After_an_unsubscribe_nothing_more_is_sent()
	{
		await using var host = await Start();
		var session = await Initialize(host);
		await Tool(host, "widgets_create", """{"body":{"name":"gear","quantity":1}}""", session);
		_ = await Subscribe(host, session, "plumb://widgets/1");
		_ = await Rpc(host, "resources/unsubscribe", """{"uri":"plumb://widgets/1"}""", session);
		_ = await Subscribe(host, session, "plumb://widgets");
		using var stream = await Open(host, session);

		await Tool(host, "widgets_update", """{"id":"1","body":{"id":1,"name":"changed","quantity":2}}""", session);

		JsonNode.Parse((await stream.Next())!)!["params"]!["uri"]!.GetValue<string>().Should().Be("plumb://widgets");
	}

	[Test]
	public async Task Ending_a_session_ends_what_it_subscribed_to()
	{
		await using var host = await Start();
		var session = await Initialize(host);
		using var end = new HttpRequestMessage(HttpMethod.Delete, "/mcp");
		end.Headers.Add("Mcp-Session-Id", session);

		using var ended = await host.Client.SendAsync(end);
		var (after, _) = await Rpc(host, "resources/subscribe", """{"uri":"plumb://widgets"}""", session);

		ended.StatusCode.Should().Be(HttpStatusCode.NoContent);
		after.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_second_stream_of_one_session_is_a_conflict()
	{
		await using var host = await Start();
		var session = await Initialize(host);
		using var first = await Open(host, session);

		using var second = await Open(host, session);

		first.Should().NotBeNull();
		second.Should().NotBeNull();
		using var probe = new HttpRequestMessage(HttpMethod.Get, "/mcp");
		probe.Headers.Add("Mcp-Session-Id", session);
		using var response = await host.Client.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead);
		response.StatusCode.Should().Be(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task A_subscriber_is_told_of_its_own_tenants_writes_and_not_of_anothers()
	{
		await using var host = await Start(tenants: true);
		var session = await Initialize(host);
		(await Subscribe(host, session, "plumb://parchments", "acme"))!["result"].Should().NotBeNull();
		using var stream = await Open(host, session);

		await Tool(host, "parchments_create", """{"body":{"text":"for globex"}}""", session, "globex");
		await Tool(host, "parchments_create", """{"body":{"text":"for acme"}}""", session, "acme");

		JsonNode.Parse((await stream.Next())!)!["params"]!["uri"]!.GetValue<string>().Should().Be("plumb://parchments");
		using var more = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
		var second = async () => await stream.Next().WaitAsync(more.Token);
		await second.Should().ThrowAsync<OperationCanceledException>();
	}

	[Test]
	public async Task A_tool_of_an_app_with_tenants_is_called_for_the_tenant_of_the_request_and_for_none_without_one()
	{
		await using var host = await Start(tenants: true);

		var (_, acme) = await Rpc(host, "tools/call", """{"name":"parchments_list","arguments":{}}""", null, "acme");
		var (_, nobody) = await Rpc(host, "tools/call", """{"name":"parchments_list","arguments":{}}""", null);

		acme!["result"]!["content"]![0]!["text"]!.GetValue<string>().Should().Contain("Acme's").And.NotContain("Globex's");
		nobody!["result"]!["isError"]!.GetValue<bool>().Should().BeTrue();
	}
}
