using System.ComponentModel.DataAnnotations;
using Nullean.Entities;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Snapshot
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A snapshot needs a title.")]
	public string Title { get; init; } = "";

	public StoredFile? Photo { get; init; }
}

/// <summary>A record with a file on its own form.</summary>
public sealed class SnapshotsModule : Module<Snapshot, int, MemoryStore<Snapshot, int>>
{
	protected override void Configure(ModuleBuilder<Snapshot, int, MemoryStore<Snapshot, int>> f) => f.UseMemoryStore();
}

[Constraints]
public sealed partial record Passport
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A passport needs a name.")]
	public string Name { get; init; } = "";

	[Required(ErrorMessage = "A passport needs a scan.")]
	public StoredFile? Scan { get; init; }
}

/// <summary>A record whose file is required.</summary>
public sealed class PassportsModule : Module<Passport, int, MemoryStore<Passport, int>>
{
	protected override void Configure(ModuleBuilder<Passport, int, MemoryStore<Passport, int>> f) => f.UseMemoryStore();
}
