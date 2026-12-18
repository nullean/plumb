using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Ledger.Web;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>A module over a real database: the example keeps its entries in SQLite, so what these show is what a store does that is not in memory.</summary>
public class LedgerTests
{
	private static string NewFile() => Path.Combine(Path.GetTempPath(), $"ledger-{Guid.NewGuid():N}.db");

	private static PlumbHost Start(string file) => PlumbHost.ForApp<LedgerMarker>(services => _ = services.AddSingleton(new EntryStore(file)));

	private static async Task<JsonNode> Make(PlumbHost host, string title)
	{
		using var created = await host.SendAsync(HttpMethod.Post, "/entries", json: $$"""{"title":"{{title}}","text":"t"}""");
		created.StatusCode.Should().Be(HttpStatusCode.Created);
		return JsonNode.Parse(await created.Content.ReadAsStringAsync())!;
	}

	[Test]
	public async Task What_is_written_is_read_back_through_every_route()
	{
		var file = NewFile();
		await using var host = Start(file);

		var entry = await Make(host, "Rent");
		var id = entry["id"]!.GetValue<int>();
		using var shown = await host.SendAsync(HttpMethod.Get, $"/entries/{id}");
		using var listed = await host.SendAsync(HttpMethod.Get, "/entries");
		using var unversioned = await host.SendAsync(HttpMethod.Delete, $"/entries/{id}");
		using var gone = await Send(host, HttpMethod.Delete, id, "\"1\"", null);
		using var after = await host.SendAsync(HttpMethod.Get, $"/entries/{id}");

		JsonNode.Parse(await shown.Content.ReadAsStringAsync())!["title"]!.ToString().Should().Be("Rent");
		JsonNode.Parse(await listed.Content.ReadAsStringAsync())!.AsArray().Should().ContainSingle();
		unversioned.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
		gone.IsSuccessStatusCode.Should().BeTrue();
		after.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Entries_outlive_the_host_because_they_are_in_the_file()
	{
		var file = NewFile();
		await using (var first = Start(file))
			_ = await Make(first, "Kept");

		await using var second = Start(file);
		using var listed = await second.SendAsync(HttpMethod.Get, "/entries");

		(await listed.Content.ReadAsStringAsync()).Should().Contain("Kept");
	}

	[Test]
	public async Task A_rule_of_the_entry_is_refused_before_the_database()
	{
		await using var host = Start(NewFile());

		using var response = await host.SendAsync(HttpMethod.Post, "/entries", json: """{"title":""}""");
		using var listed = await host.SendAsync(HttpMethod.Get, "/entries");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).Should().Contain("An entry needs a title.");
		JsonNode.Parse(await listed.Content.ReadAsStringAsync())!.AsArray().Should().BeEmpty();
	}

	[Test]
	public async Task Text_that_looks_like_sql_is_only_text()
	{
		await using var host = Start(NewFile());
		const string nasty = "x'); drop table entries; --";

		var entry = await Make(host, nasty);
		using var listed = await host.SendAsync(HttpMethod.Get, "/entries");

		JsonNode.Parse(await listed.Content.ReadAsStringAsync())!.AsArray().Single()!["title"]!.ToString().Should().Be(nasty);
		entry["id"].Should().NotBeNull();
	}

	[Test]
	public async Task A_write_from_a_stale_read_is_refused()
	{
		await using var host = Start(NewFile());
		var id = (await Make(host, "Rent"))["id"]!.GetValue<int>();

		using var withoutVersion = await host.SendAsync(HttpMethod.Put, $"/entries/{id}", json: """{"title":"Rent","text":"a"}""");
		using var first = await Put(host, id, "\"1\"", "b");
		using var stale = await Put(host, id, "\"1\"", "c");
		using var current = await Put(host, id, first.Headers.ETag!.Tag, "d");

		withoutVersion.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
		first.StatusCode.Should().Be(HttpStatusCode.OK);
		stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
		current.StatusCode.Should().Be(HttpStatusCode.OK);
		JsonNode.Parse(await current.Content.ReadAsStringAsync())!["version"]!.GetValue<int>().Should().Be(3);
	}

	[Test]
	public async Task Of_writers_holding_the_same_version_only_one_wins_because_the_database_compares_as_it_writes()
	{
		await using var host = Start(NewFile());
		var id = (await Make(host, "Rent"))["id"]!.GetValue<int>();

		// the module reads the version before it writes: with every writer past that check, only the statement itself can stop the others
		var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Put(host, id, "\"1\"", $"writer {i}")));

		responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
		// 412 where the module's own check saw the new version, 409 where only the statement could tell
		responses
			.Where(r => r.StatusCode != HttpStatusCode.OK)
			.Should()
			.OnlyContain(r => r.StatusCode == HttpStatusCode.PreconditionFailed || r.StatusCode == HttpStatusCode.Conflict);
	}

	[Test]
	public async Task Entries_are_listed_in_the_order_they_were_made()
	{
		await using var host = Start(NewFile());

		foreach (var title in new[] { "b", "a", "c" })
			_ = await Make(host, title);
		using var listed = await host.SendAsync(HttpMethod.Get, "/entries");

		JsonNode.Parse(await listed.Content.ReadAsStringAsync())!.AsArray().Select(e => e!["title"]!.ToString()).Should().Equal("b", "a", "c");
	}

	[Test]
	public async Task A_store_called_at_once_loses_no_write()
	{
		await using var host = Start(NewFile());

		var made = await Task.WhenAll(Enumerable.Range(0, 25).Select(i => Make(host, $"e{i}")));
		using var listed = await host.SendAsync(HttpMethod.Get, "/entries");

		made.Select(m => m["id"]!.GetValue<int>()).Distinct().Should().HaveCount(25);
		JsonNode.Parse(await listed.Content.ReadAsStringAsync())!.AsArray().Should().HaveCount(25);
	}

	private static Task<HttpResponseMessage> Put(PlumbHost host, int id, string version, string text) =>
		Send(host, HttpMethod.Put, id, version, $$"""{"title":"Rent","text":"{{text}}"}""");

	private static async Task<HttpResponseMessage> Send(PlumbHost host, HttpMethod method, int id, string version, string? json)
	{
		using var request = new HttpRequestMessage(method, $"/entries/{id}");
		request.Headers.Accept.ParseAdd("application/json");
		request.Headers.TryAddWithoutValidation("If-Match", version);
		if (json is not null)
			request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request);
	}
}
