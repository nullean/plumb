namespace Nullean.Plumb.Tests;

public sealed record Pebble
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
	public int Weight { get; init; }
}

public enum PebbleField
{
	Name,
	Weight
}

public sealed record PebbleQuery
{
	public string? Q { get; init; }
	public Sort<PebbleField> Sort { get; init; } = Sort<PebbleField>.By(PebbleField.Name);
	public int? Limit { get; init; }
	public bool Total { get; init; }
	public string? Cursor { get; init; }
}

public sealed class PebbleStore
{
	private static readonly Pebble[] Pebbles =
	[
		new() { Id = 1, Name = "flint", Weight = 30 },
		new() { Id = 2, Name = "agate", Weight = 10 },
		new() { Id = 3, Name = "onyx", Weight = 30 },
		new() { Id = 4, Name = "jade", Weight = 20 },
		new() { Id = 5, Name = "opal", Weight = 5 },
		new() { Id = 6, Name = "quartz", Weight = 50 },
		new() { Id = 7, Name = "basalt", Weight = 40 }
	];

	public PebbleQuery? Asked { get; private set; }

	public Paged<Pebble> Page(PebbleQuery query)
	{
		Asked = query;
		IOrderedEnumerable<Pebble>? ordered = null;
		foreach (var (field, descending) in query.Sort.Fields)
		{
			Func<Pebble, object> key = field == PebbleField.Name ? p => p.Name : p => p.Weight;
			ordered = ordered is null
				? descending ? Pebbles.OrderByDescending(key) : Pebbles.OrderBy(key)
				: descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
		}
		var all = (ordered ?? Pebbles.OrderBy(p => p.Id)).ToArray();
		var from = int.Parse(query.Cursor ?? "0", System.Globalization.CultureInfo.InvariantCulture);
		var size = query.Limit ?? 3;
		var page = all.Skip(from).Take(size).ToArray();
		return new Paged<Pebble>(page, from + page.Length < all.Length ? $"{from + page.Length}" : null)
		{
			Previous = from == 0 ? null : from - size <= 0 ? "" : $"{from - size}",
			Total = query.Total ? all.Length : null,
			// ?q=keyset stands for a store whose cursor says nothing of page 3
			Jump = query.Q != "keyset" && from % size == 0
				? new PageJump((from / size) + 1, size, n => n == 1 ? "" : ((n - 1) * size).ToString(System.Globalization.CultureInfo.InvariantCulture))
				: null
		};
	}
}

[GenerateClient]
public sealed class PebblesModule : Module<Pebble, int, PebbleStore>
{
	protected override void Configure(ModuleBuilder<Pebble, int, PebbleStore> f) =>
		f.List.Query<PebbleQuery>().UsePaged((s, query) => s.Page(query)).Limit(5).CacheControl("max-age=5");
}
