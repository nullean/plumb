using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>What Plumb says about the writes it performs, to whoever watches the module.</summary>
public sealed class ChangeFeedTests
{
	private static async Task<HttpResponseMessage> Write(Host host, HttpMethod method, string path, string? json = null, string? version = null)
	{
		using var request = new HttpRequestMessage(method, path);
		if (version is not null)
			request.Headers.TryAddWithoutValidation("If-Match", version);
		request.Headers.Accept.ParseAdd("application/json");
		if (json is not null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request);
	}

	private static async Task<List<Change<T>>> Take<T>(IAsyncEnumerator<Change<T>> changes, int count) where T : class
	{
		var taken = new List<Change<T>>();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		while (taken.Count < count && await changes.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
			taken.Add(changes.Current);
		return taken;
	}

	[Test]
	public async Task A_create_an_update_and_an_action_are_published_with_what_they_did()
	{
		await using var host = await Host.Start();
		using var stop = new CancellationTokenSource();
		await using var changes = host.Changes.For<Widget>().Watch(stop.Token).GetAsyncEnumerator(stop.Token);

		using var created = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"gear\",\"quantity\":2}");
		using var updated = await Write(host, HttpMethod.Put, "/widgets/1", "{\"id\":1,\"name\":\"cog\",\"quantity\":3}");
		using var taken = await Write(host, HttpMethod.Post, "/widgets/1/take");

		created.StatusCode.Should().Be(HttpStatusCode.Created);
		var seen = await Take(changes, 3);
		seen
			.Select(c => (c.Kind, c.Id, c.Action))
			.Should()
			.Equal((ChangeKind.Created, "2", null), (ChangeKind.Updated, "1", null), (ChangeKind.Acted, "1", "take"));
		seen[0].Item!.Name.Should().Be("gear");
		seen[1].Item!.Name.Should().Be("cog");
		await stop.CancelAsync();
	}

	[Test]
	public async Task A_delete_is_published_without_an_item()
	{
		await using var host = await Host.Start();
		await using var changes = host.Changes.For<Memo>().Watch().GetAsyncEnumerator();

		using var removed = await Write(host, HttpMethod.Delete, "/memos/1", version: "\"1\"");

		var seen = await Take(changes, 1);
		removed.IsSuccessStatusCode.Should().BeTrue();
		seen.Should().ContainSingle().Which.Should().Match<Change<Memo>>(c => c.Kind == ChangeKind.Deleted && c.Id == "1" && c.Item == null);
	}

	[Test]
	public async Task A_write_that_fails_publishes_nothing()
	{
		await using var host = await Host.Start();
		var published = 0;
		using var subscription = host
			.Changes
			.For<Widget>()
			.Subscribe(_ =>
			{
				Interlocked.Increment(ref published);
				return ValueTask.CompletedTask;
			});

		using var invalid = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"\",\"quantity\":-1}");
		using var missing = await Write(host, HttpMethod.Post, "/memos/99/publish");
		await Task.Delay(200);

		invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		published.Should().Be(0);
	}

	[Test]
	public async Task A_subscriber_that_throws_does_not_stop_the_next_change_or_the_write()
	{
		await using var host = await Host.Start();
		var seen = new List<string?>();
		var both = new TaskCompletionSource();
		using var subscription = host
			.Changes
			.For<Widget>()
			.Subscribe(change =>
			{
				lock (seen)
				{
					seen.Add(change.Item!.Name);
					if (seen.Count == 2)
						_ = both.TrySetResult();
				}
				throw new InvalidOperationException("no");
			});

		using var first = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"a\"}");
		using var second = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"b\"}");
		await both.Task.WaitAsync(TimeSpan.FromSeconds(10));

		first.StatusCode.Should().Be(HttpStatusCode.Created);
		seen.Should().Equal("a", "b");
	}

	[Test]
	public async Task A_disposed_subscription_hears_nothing_more()
	{
		await using var host = await Host.Start();
		var count = 0;
		var subscription = host
			.Changes
			.For<Widget>()
			.Subscribe(_ =>
			{
				Interlocked.Increment(ref count);
				return ValueTask.CompletedTask;
			});
		using var one = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"a\"}");
		await Task.Delay(200);
		subscription.Dispose();

		using var two = await Write(host, HttpMethod.Post, "/widgets", "{\"name\":\"b\"}");
		await Task.Delay(200);

		count.Should().Be(1);
	}

	[Test]
	public async Task Whatever_is_written_every_watcher_sees_each_change_once_and_in_order()
	{
		var names = Gen.Char["abcdef"].Select(c => c.ToString()).List[1, 8];
		foreach (var written in Enumerable.Range(0, 10).Select(_ => names.Single()))
		{
			await using var host = await Host.Start();
			await using var a = host.Changes.For<Widget>().Watch().GetAsyncEnumerator();
			await using var b = host.Changes.For<Widget>().Watch().GetAsyncEnumerator();

			foreach (var name in written)
			{
				using var response = await Write(host, HttpMethod.Post, "/widgets", $"{{\"name\":\"{name}\"}}");
				response.StatusCode.Should().Be(HttpStatusCode.Created);
			}

			(await Take(a, written.Count)).Select(c => c.Item!.Name).Should().Equal(written);
			(await Take(b, written.Count)).Select(c => c.Item!.Name).Should().Equal(written);
		}
	}

	[Test]
	public async Task Events_with_changes_streams_what_a_write_changed_with_no_code_in_the_service()
	{
		await using var host = await Host.Start();
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using var request = new HttpRequestMessage(HttpMethod.Get, "/memos/events");
		request.Headers.Accept.ParseAdd("text/event-stream");
		using var stream = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
		using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(stop.Token));

		using var changed = await Write(host, HttpMethod.Put, "/memos/1", "{\"id\":1,\"text\":\"renamed\"}", "\"1\"");
		string? data = null;
		while (await reader.ReadLineAsync(stop.Token) is { } line)
		{
			if (!line.StartsWith("data:", StringComparison.Ordinal))
				continue;
			data = line;
			break;
		}

		changed.IsSuccessStatusCode.Should().BeTrue();
		data.Should().Contain("renamed");
	}
}
