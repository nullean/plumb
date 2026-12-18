using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Sprocket
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A sprocket needs a name.")]
	public string Name { get; init; } = "";

	public int Levers { get; init; }
}

public sealed class SprocketStore
{
	public Dictionary<int, Sprocket> Items { get; } = [];

	public Sprocket Add(Sprocket c) => Items[Items.Count + 1] = c with { Id = Items.Count + 1 };

	public Sprocket? Find(int id) => Items.GetValueOrDefault(id);
}

/// <summary>Create, show and a merge patch that does what a patch should.</summary>
[Module("/sprockets")]
public sealed class SprocketsModule : Module<Sprocket, int, SprocketStore>
{
	protected override void Configure(ModuleBuilder<Sprocket, int, SprocketStore> f)
	{
		f.Create.Use((s, c) => s.Add(c));
		f.Show.Use((s, id) => s.Find(id));
		f.Patch.Use((s, id, patch) => s.Items[id] = patch.Value with { Id = id });
	}
}

[Constraints]
public sealed partial record Trinket
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A trinket needs a name.")]
	public string Name { get; init; } = "";

	public int Levers { get; init; }
}

/// <summary>A patch that falls over on a negative number, which a client can send.</summary>
[Module("/leaky")]
public sealed class LeakyTrinketsModule : Module<Trinket, int, MemoryStore<Trinket, int>>
{
	protected override void Configure(ModuleBuilder<Trinket, int, MemoryStore<Trinket, int>> f)
	{
		f.UseMemoryStore();
		f.Patch.Use(
			(s, id, patch) => patch.Value.Levers < 0 ? throw new InvalidOperationException("no negative levers") : s.Replace(id, patch.Value with { Id = id })
		);
	}
}

[Constraints]
public sealed partial record Strongbox
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A strongbox needs a name.")]
	public string Name { get; init; } = "";
}

/// <summary>Everything of it is for someone signed in.</summary>
[Module("/locked")]
public sealed class StrongboxesModule : Module<Strongbox, int, MemoryStore<Strongbox, int>>
{
	protected override void Configure(ModuleBuilder<Strongbox, int, MemoryStore<Strongbox, int>> f)
	{
		f.UseMemoryStore();
		f.Patch.Use((s, id, patch) => s.Replace(id, patch.Value with { Id = id }));
		f.Group(g => g.RequireAuthorization());
	}
}
