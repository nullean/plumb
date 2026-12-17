namespace Nullean.Plumb.Tests;

/// <summary>A search hit: no id of its own, so it is only ever listed.</summary>
public sealed record Hit
{
	public string Title { get; init; } = "";

	public int Score { get; init; }
}

public sealed class HitStore
{
	public IReadOnlyList<Hit> Search() => [new Hit { Title = "alpha", Score = 3 }, new Hit { Title = "beta", Score = 9 }];
}

[Module("/hits")]
public sealed class HitsModule : Module<Hit, Singleton, HitStore>
{
	protected override void Configure(ModuleBuilder<Hit, Singleton, HitStore> f) => f.List.Use(s => s.Search());
}
