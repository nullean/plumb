namespace Nullean.Plumb.Tests;

public sealed record Rack
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

/// <summary>A book on a rack: the rack is in the path.</summary>
public sealed record RackBook
{
	public int Id { get; init; }
	public string Title { get; init; } = "";
}

public sealed record Cellar
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed record Hatch
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed record Lounge
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed class RackStore
{
	public IReadOnlyList<Rack> All { get; } = [new() { Id = 1, Name = "Poetry" }, new() { Id = 2, Name = "Maps" }];

	public IReadOnlyList<RackBook> On(int rack) => [new() { Id = rack * 10, Title = $"Book on {rack}" }];
}

/// <summary>Titled and put after the modules that say nothing.</summary>
[Nav("Stacks", Order = 5)]
public sealed class RacksModule : Module<Rack, int, RackStore>
{
	protected override void Configure(ModuleBuilder<Rack, int, RackStore> f)
	{
		f.List.Use(s => s.All);
		f.Show.Use((s, id) => s.All.FirstOrDefault(x => x.Id == id));
	}
}

public sealed class RackBooksModule : Module<RackBook, int, RackStore>
{
	protected override string Pattern => "/racks/{rack}/books";

	protected override void Configure(ModuleBuilder<RackBook, int, RackStore> f)
	{
		f.List.Use((s, request) => s.On(request.Parent<int>("rack")));
		f.Show.Use((s, id, request) => s.On(request.Parent<int>("rack")).FirstOrDefault(b => b.Id == id));
	}
}

[Nav(Hidden = true)]
public sealed class CellarsModule : Module<Cellar, int, RackStore>
{
	protected override void Configure(ModuleBuilder<Cellar, int, RackStore> f) => f.List.Use(_ => []);
}

/// <summary>Has an item page and no list, so there is nothing to link to.</summary>
public sealed class HatchesModule : Module<Hatch, int, RackStore>
{
	protected override void Configure(ModuleBuilder<Hatch, int, RackStore> f) => f.Show.Use((_, id) => new Hatch { Id = id, Name = "Trap" });
}

[Nav("Start here", Order = -5)]
public sealed class LoungesModule : Module<Lounge, int, RackStore>
{
	protected override void Configure(ModuleBuilder<Lounge, int, RackStore> f) => f.List.Use(_ => []);
}
