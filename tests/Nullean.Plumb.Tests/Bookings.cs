namespace Nullean.Plumb.Tests;

public sealed record Booking
{
	public int Id { get; init; }

	public string Title { get; init; } = "";

	/// <summary>The key of a room: which one is not something to type.</summary>
	public int RoomId { get; init; }
}

public sealed class BookingStore
{
	public List<Booking> Items { get; } = [new Booking { Id = 1, Title = "Standup", RoomId = 2 }];

	public Booking Add(Booking booking) => booking with { Id = Items.Count + 1 };
}

public sealed class BookingsModule : Module<Booking, int, BookingStore>
{
	protected override void Configure(ModuleBuilder<Booking, int, BookingStore> f)
	{
		f.List.Use(s => s.Items);
		f.Show.Use((s, id) => s.Items.FirstOrDefault(b => b.Id == id));
		f.Create.Use((s, booking) => s.Add(booking));
		f.Update.Use((s, id, booking) => booking with { Id = id });
	}
}
