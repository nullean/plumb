namespace Nullean.Plumb.Tests;

public sealed record Stone
{
	public int Id { get; init; }

	public string Name { get; init; } = "";
}

/// <summary>Plain CRUD: nothing but the entity and a line.</summary>
public sealed class StonesModule : Module<Stone, int, MemoryStore<Stone, int>>
{
	protected override void Configure(ModuleBuilder<Stone, int, MemoryStore<Stone, int>> f) => f.UseMemoryStore();
}
