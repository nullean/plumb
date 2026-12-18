using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Shard
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A shard needs a name.")]
	public string Name { get; init; } = "";

	public int Edges { get; init; }
}

public sealed record Flake
{
	public string Key { get; init; } = "";

	public string Name { get; init; } = "";
}

public static class Shards
{
	/// <summary>A store over a file of its own, which is what a test host gets.</summary>
	public static SqliteStore<Shard, int> NewStore() =>
		new(Path.Combine(Path.GetTempPath(), $"shards-{Guid.NewGuid():N}.db"), "shards", TestJson.Default.Shard, (s, id) => s with { Id = id });
}

/// <summary>Plain CRUD over SQLite: the entity and a line.</summary>
public sealed class ShardsModule : Module<Shard, int, SqliteStore<Shard, int>>
{
	protected override void Configure(ModuleBuilder<Shard, int, SqliteStore<Shard, int>> f) => f.UseStore();
}
