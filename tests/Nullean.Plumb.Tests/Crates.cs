using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Crate
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A crate needs a name.")]
	public string Name { get; init; } = "";

	public int Weight { get; init; }
	public bool Sealed { get; init; }
	public DateOnly? Packed { get; init; }
	public Colour Colour { get; init; }

	public static readonly ConstraintSet<Crate> Rules = Constraints<Crate>.Define.Must(c => c.Weight, w => w >= 0, "A weight is never negative.");
}

public sealed class CrateStore
{
	private readonly Lock _gate = new();
	public List<Crate> Items { get; } = [];

	public Crate Add(Crate crate)
	{
		lock (_gate)
		{
			// a name the service refuses, which a row can carry: the one thing a rule cannot say
			if (crate.Name == "taken")
				throw new ConstraintViolationException([Violation.Error("name", "That name is taken.")]);
			var added = crate with { Id = Items.Count + 1 };
			Items.Add(added);
			return added;
		}
	}

	public Crate? Find(int id)
	{
		lock (_gate)
			return Items.Find(c => c.Id == id);
	}
}

/// <summary>Rows in bulk: the default, which makes none unless every row is valid.</summary>
[Module("/crates")]
public sealed class CratesModule : Module<Crate, int, CrateStore>
{
	protected override void Configure(ModuleBuilder<Crate, int, CrateStore> f)
	{
		f.Create.Use((s, c) => s.Add(c));
		f.Show.Use((s, id) => s.Find(id));
		f.List.Use(s => s.Items);
		f.Import.MaxRows(5).Use();
	}
}

[Constraints]
public sealed partial record Pallet
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A pallet needs a name.")]
	public string Name { get; init; } = "";
}

public sealed class PalletStore
{
	public List<Pallet> Items { get; } = [];

	public Pallet Add(Pallet pallet)
	{
		if (pallet.Name == "taken")
			throw new ConstraintViolationException([Violation.Error("name", "That name is taken.")]);
		var added = pallet with { Id = Items.Count + 1 };
		Items.Add(added);
		return added;
	}
}

/// <summary>Rows in bulk that makes the valid ones and says which were not.</summary>
[Module("/pallets")]
public sealed class PalletsModule : Module<Pallet, int, PalletStore>
{
	protected override void Configure(ModuleBuilder<Pallet, int, PalletStore> f)
	{
		f.Create.Use((s, p) => s.Add(p));
		f.Import.AcceptValid().MaxBytes(300).Use();
	}
}
