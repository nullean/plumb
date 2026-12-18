using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Ledger.Web;

/// <summary>One line of a ledger. <see cref="Version"/> is what the database counts up on every write: the module's ETag.</summary>
[Constraints]
public sealed partial record Entry
{
	public int Id { get; init; }

	[Required(ErrorMessage = "An entry needs a title.")]
	[StringLength(120)]
	public string Title { get; init; } = "";

	public string Text { get; init; } = "";

	[Editable(false)]
	public int Version { get; init; } = 1;
}
