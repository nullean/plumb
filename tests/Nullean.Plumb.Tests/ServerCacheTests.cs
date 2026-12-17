using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>An answer kept on the server until a write that Plumb performs makes it stale.</summary>
public sealed class ServerCacheTests
{
	private static async Task<(HttpStatusCode Status, string Body)> Get(
		Host host,
		string path,
		string accept = "application/json",
		Action<HttpRequestMessage>? with = null
	)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		with?.Invoke(request);
		using var response = await host.Client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	private static async Task<HttpStatusCode> Write(Host host, HttpMethod method, string path, string? json = null)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (json is not null)
			request.Content = new StringContent(json, Encoding.UTF8, "application/json");
		using var response = await host.Client.SendAsync(request);
		return response.StatusCode;
	}

	[Test]
	public async Task The_same_question_is_answered_from_the_cache()
	{
		await using var host = await Host.Start();

		var first = await Get(host, "/folios");
		var second = await Get(host, "/folios");
		var item = await Get(host, "/folios/1");
		await Get(host, "/folios/1");

		second.Should().Be(first);
		host.Folios.Listed.Should().Be(1);
		host.Folios.Shown.Should().Be(1);
		item.Body.Should().Contain("one");
	}

	[Test]
	public async Task A_write_evicts_the_list_and_the_item_it_names_and_not_another_item()
	{
		await using var host = await Host.Start();
		await Get(host, "/folios");
		await Get(host, "/folios/1");
		await Get(host, "/folios/2");

		var status = await Write(host, HttpMethod.Put, "/folios/1", "{\"title\":\"uno\"}");
		var shown = host.Folios.Shown;

		((int)status).Should().BeInRange(200, 299);
		(await Get(host, "/folios/1")).Body.Should().Contain("uno");
		(await Get(host, "/folios")).Body.Should().Contain("uno");
		await Get(host, "/folios/2");
		host.Folios.Shown.Should().Be(shown + 1);
		host.Folios.Listed.Should().Be(2);
	}

	[Test]
	public async Task A_create_a_delete_and_an_action_on_the_collection_each_evict()
	{
		await using var host = await Host.Start();
		await Get(host, "/folios");
		(await Write(host, HttpMethod.Post, "/folios", "{\"title\":\"three\"}")).Should().Be(HttpStatusCode.Created);
		(await Get(host, "/folios")).Body.Should().Contain("three");
		await Get(host, "/folios/2");

		((int)(await Write(host, HttpMethod.Delete, "/folios/2"))).Should().BeInRange(200, 299);
		(await Get(host, "/folios/2")).Status.Should().Be(HttpStatusCode.NotFound);
		(await Get(host, "/folios/1")).Status.Should().Be(HttpStatusCode.OK);
		((int)(await Write(host, HttpMethod.Post, "/folios/clear"))).Should().BeInRange(200, 299);

		(await Get(host, "/folios")).Body.Should().Be("[]");
		(await Get(host, "/folios/1")).Status.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_request_with_an_identity_or_a_cookie_is_never_served_from_it_nor_stored()
	{
		await using var host = await Host.Start();

		await Get(host, "/folios", with: r => r.Headers.Add("X-User", "ada"));
		await Get(host, "/folios", with: r => r.Headers.Add("Cookie", "a=b"));
		await Get(host, "/folios", with: r => r.Headers.TryAddWithoutValidation("Authorization", "Bearer x"));
		await Get(host, "/folios");

		host.Folios.Listed.Should().Be(4);
	}

	[Test]
	public async Task A_page_is_not_stored_and_each_representation_has_its_own_entry()
	{
		await using var host = await Host.Start();

		await Get(host, "/folios", "text/html");
		await Get(host, "/folios", "text/html");
		var json = await Get(host, "/folios");
		await Get(host, "/folios");

		host.Folios.Listed.Should().Be(3);
		json.Body.Should().StartWith("[");
	}

	[Test]
	public async Task Whatever_is_written_a_read_afterwards_is_never_stale()
	{
		var title = Gen.Char["abcdef"].Select(c => c.ToString());
		var steps = Gen.Select(Gen.Bool, title).List[1, 6];
		foreach (var script in Enumerable.Range(0, 8).Select(_ => steps.Single()))
		{
			await using var host = await Host.Start();
			var expected = "one";
			foreach (var (read, text) in script)
			{
				if (!read)
				{
					((int)(await Write(host, HttpMethod.Put, "/folios/1", $"{{\"title\":\"{text}\"}}"))).Should().BeInRange(200, 299);
					expected = text;
				}
				(await Get(host, "/folios/1")).Body.Should().Contain($"\"{expected}\"");
				(await Get(host, "/folios")).Body.Should().Contain($"\"{expected}\"");
			}
		}
	}
}
