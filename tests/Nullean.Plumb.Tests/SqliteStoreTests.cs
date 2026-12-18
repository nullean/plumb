using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>Entities as documents in a SQLite file.</summary>
public sealed class SqliteStoreTests
{
	private static string NewFile() => Path.Combine(Path.GetTempPath(), $"sqlite-store-{Guid.NewGuid():N}.db");

	private static SqliteStore<Shard, int> Store(string? file = null, string table = "shards") =>
		new(file ?? NewFile(), table, TestJson.Default.Shard, (s, id) => s with { Id = id });

	private static Task<PlumbHost> Start() =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddHtml();
			},
			app => app.MapModules()
		);

	[Test]
	public async Task A_store_adds_finds_replaces_lists_in_order_and_removes()
	{
		var store = Store();

		var a = store.Add(new Shard { Id = 99, Name = "a", Edges = 3 });
		var b = store.Add(new Shard { Name = "b" });
		var replaced = store.Replace(a.Id, new Shard { Id = 5, Name = "a2" });
		var missing = store.Replace(1234, new Shard { Name = "x" });
		var removed = store.Remove(b.Id);
		var removedAgain = store.Remove(b.Id);

		(a.Id, b.Id).Should().Be((1, 2));
		replaced.Should().BeEquivalentTo(new Shard { Id = 1, Name = "a2" });
		missing.Should().BeNull();
		(removed, removedAgain).Should().Be((true, false));
		store.All().Should().Equal(new Shard { Id = 1, Name = "a2" });
		store.Find(1).Should().Be(new Shard { Id = 1, Name = "a2" });
		store.Find(2).Should().BeNull();
		await Task.CompletedTask;
	}

	[Test]
	public async Task What_was_stored_is_there_for_the_next_store_over_the_file_and_ids_are_not_reused()
	{
		var file = NewFile();
		var first = Store(file);
		_ = first.Add(new Shard { Name = "one" });
		var second = first.Add(new Shard { Name = "two" });
		_ = first.Remove(second.Id);

		var again = Store(file);
		var third = again.Add(new Shard { Name = "three" });

		again.All().Select(s => s.Name).Should().Equal("one", "three");
		third.Id.Should().Be(3);
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_table_name_that_is_not_plain_is_refused_before_it_reaches_sql()
	{
		foreach (var name in new[] { "", "a b", "a;drop table x", "1abc", "a-b", "x\"", "a.b" })
		{
			var make = () => Store(table: name);
			make.Should().Throw<ArgumentException>(name);
		}

		var memory = () => new SqliteStore<Shard, int>(":memory:", "shards", TestJson.Default.Shard, (s, id) => s with { Id = id });
		memory.Should().Throw<ArgumentException>();
		await Task.CompletedTask;
	}

	[Test]
	public async Task Text_that_looks_like_sql_is_only_text_and_two_tables_do_not_mix()
	{
		var file = NewFile();
		var shards = Store(file);
		var others = Store(file, "others");

		_ = shards.Add(new Shard { Name = "x'); drop table shards; --" });
		_ = others.Add(new Shard { Name = "other" });

		shards.All().Single().Name.Should().Be("x'); drop table shards; --");
		others.All().Single().Name.Should().Be("other");
		await Task.CompletedTask;
	}

	[Test]
	public async Task String_and_guid_ids_are_made_by_the_store()
	{
		var strings = new SqliteStore<Flake, string>(NewFile(), "flakes", TestJson.Default.Flake, (p, id) => p with { Key = id });
		var guids = new SqliteStore<Flake, Guid>(NewFile(), "flakes", TestJson.Default.Flake, (p, id) => p with { Key = id.ToString() });

		var s = strings.Add(new Flake { Key = "ignored" });
		var g = guids.Add(new Flake());

		s.Key.Should().HaveLength(32).And.NotBe("ignored");
		strings.Find(s.Key).Should().Be(s);
		Guid.Parse(g.Key).Should().NotBe(Guid.Empty);
		guids.Find(Guid.Parse(g.Key)).Should().Be(g);
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_module_over_the_store_is_plain_crud_and_conforms()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/shards", new Shard { Name = "Flint", Edges = 4 });

		report.Passed.Should().Contain(p => p.StartsWith("a valid create", StringComparison.Ordinal));
		report.Failed.Should().BeEmpty();
	}

	[Test]
	public async Task A_module_over_the_store_lists_shows_replaces_and_deletes()
	{
		await using var host = await Start();

		using var created = await host.SendAsync(HttpMethod.Post, "/shards", json: """{"name":"Flint","edges":4}""");
		using var shown = await host.SendAsync(HttpMethod.Get, created.Headers.Location!.ToString());
		using var put = await host.SendAsync(HttpMethod.Put, created.Headers.Location.ToString(), json: """{"name":"Obsidian","edges":9}""");
		using var list = await host.SendAsync(HttpMethod.Get, "/shards");
		using var gone = await host.SendAsync(HttpMethod.Delete, created.Headers.Location.ToString());
		using var after = await host.SendAsync(HttpMethod.Get, created.Headers.Location.ToString());

		created.StatusCode.Should().Be(HttpStatusCode.Created);
		(await shown.Content.ReadAsStringAsync()).Should().Contain("Flint");
		put.StatusCode.Should().Be(HttpStatusCode.OK);
		(await list.Content.ReadAsStringAsync()).Should().Contain("Obsidian").And.NotContain("Flint");
		gone.IsSuccessStatusCode.Should().BeTrue();
		after.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Whatever_is_stored_comes_back_equal_and_in_the_order_it_went_in()
	{
		var names = Gen.String.Select(s => s.Length > 40 ? s[..40] : s);

		await Gen
			.Select(names, Gen.Int[-1000, 1000])
			.List[1, 12]
			.SampleAsync(
				async items =>
				{
					var store = Store();
					var stored = items.Select(i => store.Add(new Shard { Name = i.Item1, Edges = i.Item2 })).ToList();

					store.All().Should().Equal(stored);
					stored.Select(s => s.Id).Should().Equal(Enumerable.Range(1, stored.Count));
					stored.All(s => store.Find(s.Id) == s).Should().BeTrue();
					await Task.CompletedTask;
				},
				iter: 30
			);
	}

	[Test]
	public async Task Writers_at_once_lose_nothing()
	{
		var store = Store();

		await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(() => store.Add(new Shard { Name = $"s{i}" }))));

		store.All().Should().HaveCount(30);
		store.All().Select(s => s.Id).Distinct().Should().HaveCount(30);
	}

	[Test]
	public async Task Readers_and_writers_at_once_wait_for_each_other_and_none_fails()
	{
		var store = Store();
		_ = store.Add(new Shard { Name = "first" });

		await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
		{
			var mine = store.Add(new Shard { Name = $"s{i}" });
			_ = store.All();
			_ = store.Replace(mine.Id, mine with { Edges = i });
			_ = store.Find(mine.Id);
		})));

		store.All().Should().HaveCount(41);
	}
}
