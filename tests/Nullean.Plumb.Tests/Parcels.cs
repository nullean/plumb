using System.ComponentModel.DataAnnotations;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Parcel
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
	public string? Note { get; init; }

	[Range(1, 100)]
	public int Weight { get; init; } = 1;

	public int? Rush { get; init; }

	// clearing it leaves null, not what a new record starts with
	public string? Tag { get; init; } = "new";

	public Delivery Delivery { get; init; } = new();
	public string[] Labels { get; init; } = [];

	[Editable(false)]
	public int Version { get; init; } = 1;
}

public sealed record Delivery
{
	public string Street { get; init; } = "";
	public string? City { get; init; }
}

public sealed class ParcelStore
{
	public Parcel Stored { get; set; } = new()
	{
		Id = 1,
		Name = "books",
		Note = "fragile",
		Weight = 5,
		Rush = 2,
		Tag = "red",
		Delivery = new Delivery { Street = "Main St", City = "Leiden" },
		Labels = ["a", "b"]
	};

	/// <summary>What the last patch said it was given.</summary>
	public string[] Sent { get; private set; } = [];

	public bool NameSet { get; private set; }

	public Parcel? Find(int id) => id == 1 ? Stored : null;

	public Result<Parcel> Apply(Patch<Parcel> patch, string? expected)
	{
		Sent = [.. patch.Fields];
		NameSet = patch.IsSet(nameof(Parcel.Name));
		if (expected != $"{Stored.Version}")
			return new Result<Parcel>.Fail(patch.Value, [Violation.Error("conflict", "Someone else changed this parcel.")]);
		return new Result<Parcel>.Ok(Stored = patch.Value with { Version = Stored.Version + 1 });
	}
}

[GenerateClient]
public sealed class ParcelsModule : Module<Parcel, int, ParcelStore>
{
	protected override void Configure(ModuleBuilder<Parcel, int, ParcelStore> f)
	{
		f.Version(p => p.Version);
		f.Show.Use((s, id) => s.Find(id));
		f.Patch.When(p => p.Weight < 90).UseResult((s, _, patch, request) => s.Apply(patch, request.ExpectedVersion));
	}
}
