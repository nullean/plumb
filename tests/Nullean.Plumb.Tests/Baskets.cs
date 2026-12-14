namespace Nullean.Plumb.Tests;

/// <summary>A line lives under a basket: the basket is in the path, the line's number is its own segment.</summary>
public readonly record struct LineKey(int Basket, int Number);

public sealed record BasketLine
{
	public LineKey Id { get; init; }
	public string Sku { get; init; } = "";
}

/// <summary>Two values and no parent.</summary>
public sealed record LockerKey(string Region, int Number);

public sealed record Locker
{
	public LockerKey Id { get; init; } = new("eu", 0);
	public string Owner { get; init; } = "";
}

/// <summary>A child whose key is one value: the service is told the parent.</summary>
public sealed record Reply
{
	public int Id { get; init; }
	public string Text { get; init; } = "";
}

public sealed class BasketStore
{
	public Dictionary<LineKey, BasketLine> Lines { get; } = new()
	{
		[new(7, 1)] = new BasketLine { Id = new(7, 1), Sku = "apple" },
		[new(8, 1)] = new BasketLine { Id = new(8, 1), Sku = "pear" }
	};

	public IReadOnlyList<BasketLine> In(int basket) => [.. Lines.Values.Where(l => l.Id.Basket == basket)];

	public BasketLine? Find(LineKey key) => Lines.GetValueOrDefault(key);

	public BasketLine Add(BasketLine line) => Save(line with { Id = line.Id with { Number = In(line.Id.Basket).Count + 1 } });

	public BasketLine Save(BasketLine line) => Lines[line.Id] = line;
}

[GenerateClient]
public sealed class BasketLinesModule : Module<BasketLine, LineKey, BasketStore>
{
	protected override string Pattern => "/baskets/{basket}/lines";

	protected override void Configure(ModuleBuilder<BasketLine, LineKey, BasketStore> f)
	{
		f.List.Use((s, request) => s.In(request.Parent<int>("basket")));
		f.Show.Use((s, key) => s.Find(key));
		f.Create.Use((s, line) => s.Add(line));
		f.Update.Use((s, _, line) => s.Save(line));
		f.Delete.Use((s, key) => s.Lines.Remove(key));
		f.Action("double").Use((s, key) => s.Save(s.Lines[key] with { Sku = s.Lines[key].Sku + s.Lines[key].Sku }));
		f.CollectionAction("empty").Use((s, request) =>
		{
			foreach (var line in s.In(request.Parent<int>("basket")))
				_ = s.Lines.Remove(line.Id);
		});
	}
}

public sealed class LockerStore;

public sealed class LockersModule : Module<Locker, LockerKey, LockerStore>
{
	protected override void Configure(ModuleBuilder<Locker, LockerKey, LockerStore> f) => f.Show.Use((_, key) => new Locker { Id = key, Owner = "Ada" });
}

public sealed class ReplyStore;

public sealed class RepliesModule : Module<Reply, int, ReplyStore>
{
	protected override string Pattern => "/threads/{thread:int}/replies";

	protected override void Configure(ModuleBuilder<Reply, int, ReplyStore> f) =>
		f.Show.Use((_, id, request) => new Reply { Id = id, Text = $"in thread {request.Parent<int>("thread")}" });
}
