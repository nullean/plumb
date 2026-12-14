using Nullean.Entities;

namespace Nullean.Plumb.Tests;

public sealed record Address
{
	public string Street { get; init; } = "";
	public string City { get; init; } = "";
}

[Constraints]
public sealed partial record Line
{
	public string Sku { get; init; } = "";
	public int Count { get; init; } = 1;

	// no input edits it: an edit must keep it on the same row
	public Uri? Source { get; init; }

	public static readonly ConstraintSet<Line> Rules = Constraints<Line>.Define.Must(l => l.Sku, sku => sku.Length > 0, "A line needs a SKU.");
}

[Constraints]
public sealed partial record Order
{
	public int Id { get; init; }
	public string Customer { get; init; } = "";
	public Address Ship { get; init; } = new();
	public Address? Bill { get; init; }
	public IReadOnlyList<Line> Lines { get; init; } = [];
	public string[] Tags { get; init; } = [];
}

public sealed class OrderStore
{
	public Order Stored { get; set; } = new()
	{
		Id = 1,
		Customer = "Ada",
		Ship = new Address { Street = "1 Main", City = "Delft" },
		Lines =
		[
			new Line { Sku = "A", Count = 1, Source = new Uri("https://example.test/a") },
			new Line { Sku = "B", Count = 2, Source = new Uri("https://example.test/b") },
		],
		Tags = ["rush"],
	};

	public int Saves { get; private set; }

	public Order Save(Order order)
	{
		Saves++;
		return Stored = order;
	}
}

public sealed class OrdersModule : Module<Order, int, OrderStore>
{
	protected override void Configure(ModuleBuilder<Order, int, OrderStore> f)
	{
		f.Show.Use((s, id) => id == 1 ? s.Stored : null);
		f.Create.Use((s, order) => s.Save(order with { Id = 1 }));
		f.Update.Use((s, _, order) => s.Save(order));
	}
}
