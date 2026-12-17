using System.Net.ServerSentEvents;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>What a stream says on the wire: ids a browser can resume from, a name, a retry, and a comment while it is quiet.</summary>
public sealed class EventStreamTests
{
	private static async Task<string> Read(Host host, string path, string? lastEventId = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/event-stream");
		if (lastEventId is not null)
			request.Headers.Add("Last-Event-ID", lastEventId);
		using var response = await host.Client.SendAsync(request);
		return (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
	}

	[Test]
	public async Task An_event_has_an_id_a_name_and_the_stream_says_when_to_retry()
	{
		await using var host = await Host.Start();

		var body = await Read(host, "/ticks/events");

		var events = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Where(e => !e.StartsWith(':')).ToArray();
		events.Should().Equal(
			"retry: 2000",
			"id: 1\nevent: tick\ndata: {\"id\":1}",
			"id: 2\nevent: tick\ndata: {\"id\":2}",
			"id: 3\nevent: tick\ndata: {\"id\":3}"
		);
	}

	[Test]
	public async Task A_reconnecting_browser_carries_on_from_the_last_id_it_saw()
	{
		await using var host = await Host.Start();

		var body = await Read(host, "/ticks/events", lastEventId: "2");

		body.Should().Contain("id: 3\n").And.Contain("id: 5\n").And.NotContain("id: 1\n").And.NotContain("id: 2\n");
	}

	[Test]
	public async Task A_quiet_stream_sends_a_comment_to_keep_the_connection_open()
	{
		await using var host = await Host.Start();

		var body = await Read(host, "/ticks/events");

		body.Should().Contain(": keep-alive\n\n");
		body.IndexOf(": keep-alive", StringComparison.Ordinal).Should().BeLessThan(body.IndexOf("id: 1", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_heartbeat_can_be_turned_off_and_a_stream_without_ids_has_none()
	{
		await using var host = await Host.Start();

		var body = await Read(host, "/hushes/events");

		body.Should().NotContain("keep-alive").And.NotContain("id:").And.NotContain("event:").And.NotContain("retry:");
		body.Should().Contain("data: {\"id\":3}\n\n");
	}

	[Test]
	public async Task A_stream_is_not_buffered_or_cached_on_the_way()
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/hushes/events");
		request.Headers.Accept.ParseAdd("text/event-stream");

		using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

		response.Headers.CacheControl!.NoCache.Should().BeTrue();
		response.Headers.GetValues("X-Accel-Buffering").Should().Equal("no");
	}

	[Test]
	public async Task Whatever_a_fragment_says_a_client_reads_back_what_was_written()
	{
		await using var host = await Host.Start();
		var text = Gen.String[Gen.Char["ab \r\n:;<>\t\u2028é"], 0, 12];
		var failures = new List<string>();
		foreach (var says in Enumerable.Range(0, 60).Select(_ => text.Single()))
		{
			host.Tickers.Says = says;
			var body = await Read(host, "/phrases/events");
			using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
			var items = new List<string>();
			await foreach (var item in SseParser.Create(stream).EnumerateAsync())
				items.Add(item.Data);
			if (items.Count != 1 || items[0] != says.ReplaceLineEndings("\n"))
				failures.Add($"{says.ReplaceLineEndings("\\n").Replace("\u2028", "LS")} -> [{string.Join("|", items)}]");
		}

		failures.Should().BeEmpty();
	}
}
