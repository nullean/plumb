using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Jot.Domain;

/// <summary>A note and its rules. DataAnnotations for the simple ones; a chain for the rest, including one about change.</summary>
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

	/// <summary>The id of who wrote it, when they were signed in. The service's to set: forms leave it out, and a body cannot change it.</summary>
	[Editable(false)]
	public string? Owner { get; init; }

	/// <summary>A note nobody owns is everyone's.</summary>
	public bool MayBeChangedBy(string? user) => Owner is null || Owner == user;

	public IReadOnlyList<ChecklistItem> Checklist { get; init; } = [];

	public static readonly ConstraintSet<Note> Rules = Constraints<Note>
		.Define
		.Must(
			n => string.IsNullOrWhiteSpace(n.Body) || !string.Equals(n.Body.Trim(), n.Title?.Trim(), StringComparison.OrdinalIgnoreCase),
			"A body that repeats the title adds nothing."
		)
		.Configure(rule => rule.Named("body-repeats-title"))
		.Monotonic(n => n.Archived, MonotonicDirection.NonDecreasing, "An archived note stays archived.");
}

/// <summary>One line of a note's checklist.</summary>
[Constraints]
public sealed partial record ChecklistItem
{
	[Required(ErrorMessage = "A checklist item needs text.")]
	public string Text { get; init; } = "";

	public bool Done { get; init; }
}

/// <summary><c>/notes?q=brief</c></summary>
public sealed record NoteSearch
{
	public string? Q { get; init; }
}

/// <summary>The body of the rename action.</summary>
[Constraints]
public sealed partial record Rename
{
	[Required(ErrorMessage = "A note needs a title.")]
	[StringLength(80, ErrorMessage = "A title is at most 80 characters.")]
	public string Title { get; init; } = "";
}
