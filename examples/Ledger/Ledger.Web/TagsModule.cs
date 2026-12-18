using System.ComponentModel.DataAnnotations;
using Nullean.Entities;
using Nullean.Plumb;

namespace Ledger.Web;

[Constraints]
public sealed partial record Tag
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A tag needs a name.")]
	[StringLength(40)]
	public string Name { get; init; } = "";
}

/// <summary>Plain CRUD over SQLite: the entity and a line.</summary>
public sealed class TagsModule : Module<Tag, int, SqliteStore<Tag, int>>
{
	protected override void Configure(ModuleBuilder<Tag, int, SqliteStore<Tag, int>> f) => f.UseStore();
}
