using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Mechanism
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A mechanism needs a name.")]
	public string Name { get; init; } = "";

	public int Gears { get; init; }

	[Editable(false)]
	public int Version { get; init; } = 1;
}

public sealed class MechanismStore
{
	public Dictionary<int, Mechanism> Items { get; } = [];

	public Mechanism Add(Mechanism c) => Items[Items.Count + 1] = c with { Id = Items.Count + 1 };

	public Mechanism? Find(int id) => Items.GetValueOrDefault(id);

	public Mechanism? Replace(int id, Mechanism c) => Items.ContainsKey(id) ? Items[id] = c with { Id = id, Version = Items[id].Version + 1 } : null;
}

/// <summary>What a module should be: validated, versioned, and found again as it was made.</summary>
[Module("/mechanisms")]
public sealed class MechanismsModule : Module<Mechanism, int, MechanismStore>
{
	protected override void Configure(ModuleBuilder<Mechanism, int, MechanismStore> f)
	{
		f.Version(c => c.Version);
		f.Create.Use((s, c) => s.Add(c));
		f.Show.Use((s, id) => s.Find(id));
		f.Update.Use((s, id, c) => s.Replace(id, c));
	}
}

[Constraints]
public sealed partial record Gadget
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A gadget needs a name.")]
	public string Name { get; init; } = "";

	public int Gears { get; init; }

	[Editable(false)]
	public int Version { get; init; } = 1;
}

public sealed class BrokenStore
{
	public Dictionary<int, Gadget> Items { get; } = [];
}

/// <summary>What conformance exists to catch: it falls over on a negative number, loses the end of what it is given and ignores a stale version.</summary>
[Module("/broken")]
public sealed class BrokenGadgetsModule : Module<Gadget, int, BrokenStore>
{
	protected override void Configure(ModuleBuilder<Gadget, int, BrokenStore> f)
	{
		f.Create.Use((s, c) =>
		{
			if (c.Gears < 0)
				throw new InvalidOperationException("nobody expected a negative number of gears");
			return s.Items[s.Items.Count + 1] = c with { Id = s.Items.Count + 1, Name = c.Name[..Math.Min(2, c.Name.Length)] };
		});
		f.Show.Use((s, id) => s.Items.GetValueOrDefault(id));
		f.Update.Use((s, id, c) => s.Items.ContainsKey(id) ? s.Items[id] = c with { Id = id } : null);
	}
}
