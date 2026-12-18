using System.Net;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

public sealed class MemoryStoreTests
{
	private static MemoryStore<Stone, int> Store() => new(p => p.Id, (p, id) => p with { Id = id });

	[Test]
	public async Task A_module_of_one_line_lists_shows_creates_updates_and_deletes()
	{
		await using var host = await Host.Start();

		var list = await (await host.Send(HttpMethod.Get, "/stones")).Content.ReadAsStringAsync();
		using var created = await host.Send(HttpMethod.Post, "/stones", body: "{\"name\":\"Round\"}");
		using var updated = await host.Send(HttpMethod.Put, "/stones/8", body: "{\"name\":\"Flat\"}");
		var shown = await (await host.Send(HttpMethod.Get, "/stones/8")).Content.ReadAsStringAsync();
		using var deleted = await host.Send(HttpMethod.Delete, "/stones/8");
		using var gone = await host.Send(HttpMethod.Get, "/stones/8");

		list.Should().Be("[{\"id\":7,\"name\":\"Seven\"}]");
		created.StatusCode.Should().Be(HttpStatusCode.Created);
		created.Headers.Location!.ToString().Should().Be("/stones/8");
		updated.StatusCode.Should().Be(HttpStatusCode.OK);
		shown.Should().Be("{\"id\":8,\"name\":\"Flat\"}");
		deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
		gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task What_is_not_there_is_not_found_to_update_and_delete()
	{
		await using var host = await Host.Start();

		using var update = await host.Send(HttpMethod.Put, "/stones/99", body: "{\"name\":\"x\"}");
		using var delete = await host.Send(HttpMethod.Delete, "/stones/99");

		update.StatusCode.Should().Be(HttpStatusCode.NotFound);
		delete.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task An_id_in_the_body_is_not_trusted_on_create_or_update()
	{
		await using var host = await Host.Start();

		using var created = await host.Send(HttpMethod.Post, "/stones", body: "{\"id\":7,\"name\":\"Impostor\"}");
		using var updated = await host.Send(HttpMethod.Put, "/stones/7", body: "{\"id\":1,\"name\":\"Renamed\"}");

		created.Headers.Location!.ToString().Should().Be("/stones/8");
		(await updated.Content.ReadAsStringAsync()).Should().Be("{\"id\":7,\"name\":\"Renamed\"}");
	}

	[Test]
	public void Guids_strings_and_longs_are_made_without_being_asked()
	{
		var guid = new MemoryStore<Box<Guid>, Guid>(b => b.Id, (b, id) => b with { Id = id });
		var text = new MemoryStore<Box<string>, string>(b => b.Id, (b, id) => b with { Id = id });
		var wide = new MemoryStore<Box<long>, long>(b => b.Id, (b, id) => b with { Id = id }).Seed(new Box<long>(41));

		guid.Add(new(default)).Id.Should().NotBe(Guid.Empty);
		guid.Add(new(default)).Id.Should().NotBe(guid.All()[0].Id);
		text.Add(new("")).Id.Should().HaveLength(32);
		wide.Add(new(0)).Id.Should().Be(42);
	}

	private sealed record Box<TId>(TId Id);

	[Test]
	public void An_id_type_that_cannot_count_asks_for_a_way_to_make_one()
	{
		var make = () => new MemoryStore<Stone, DateTime>(_ => default, (p, _) => p);

		make.Should().Throw<ArgumentException>().WithMessage("*DateTime*newId*");
	}

	[Test]
	public void Two_seeds_with_one_id_are_refused()
	{
		var seed = () => Store().Seed(new Stone { Id = 1 }, new Stone { Id = 1 });

		seed.Should().Throw<ArgumentException>().WithMessage("*id 1*");
	}

	[Test]
	public void Any_sequence_of_operations_leaves_what_a_dictionary_would()
	{
		var operation = Gen.Int[0, 3].Select(Gen.Int[1, 6], Gen.String[Gen.Char["abc"], 1, 3]);

		operation.List[0, 40].Sample(operations =>
		{
			var store = Store();
			var model = new SortedDictionary<int, string>();
			var next = 1;
			foreach (var (kind, id, name) in operations)
			{
				switch (kind)
				{
					case 0:
						var added = store.Add(new Stone { Name = name });
						model[next] = name;
						added.Id.Should().Be(next++);
						break;
					case 1:
						(store.Replace(id, new Stone { Name = name }) is not null).Should().Be(model.ContainsKey(id));
						if (model.ContainsKey(id))
							model[id] = name;
						break;
					case 2:
						store.Remove(id).Should().Be(model.Remove(id));
						break;
					default:
						store.Find(id)?.Name.Should().Be(model.GetValueOrDefault(id));
						(store.Find(id) is null).Should().Be(!model.ContainsKey(id));
						break;
				}
			}
			store.All().OrderBy(p => p.Id).Select(p => (p.Id, p.Name)).Should().Equal(model.Select(kv => (kv.Key, kv.Value)));
		});
	}

	[Test]
	public async Task Adds_from_many_threads_get_each_an_id_of_its_own()
	{
		var store = Store();

		await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(() => store.Add(new Stone { Name = $"{i}" }))));

		store.All().Select(p => p.Id).Should().BeEquivalentTo(Enumerable.Range(1, 200));
	}
}
