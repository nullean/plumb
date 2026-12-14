using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace PlumbApp.Domain;

/// <summary>A note and its rules. DataAnnotations for the simple ones; a chain for the rest.</summary>
[Constraints]
public sealed partial record Note
{
	public Guid Id { get; init; }

	[Required(ErrorMessage = "A note needs a title.")]
	[StringLength(80, ErrorMessage = "A title is at most 80 characters.")]
	public string Title { get; init; } = "";

	[StringLength(2000, ErrorMessage = "A body is at most 2000 characters.")]
	public string? Body { get; init; }

	public bool Archived { get; init; }

	public static readonly ConstraintSet<Note> Rules = Constraints<Note>.Define.Monotonic(
		n => n.Archived,
		MonotonicDirection.NonDecreasing,
		"An archived note stays archived."
	);
}
