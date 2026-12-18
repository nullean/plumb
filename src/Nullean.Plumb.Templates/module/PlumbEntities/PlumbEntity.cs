using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace PlumbNamespace.PlumbEntities;

/// <summary>A PlumbEntity and its rules. DataAnnotations for the simple ones; a chain for the rest.</summary>
[Constraints]
public sealed partial record PlumbEntity
{
	public PlumbId Id { get; init; }

	[Required(ErrorMessage = "A PlumbEntity needs a name.")]
	[StringLength(80, ErrorMessage = "A name is at most 80 characters.")]
	public string Name { get; init; } = "";
}
