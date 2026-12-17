using System.ComponentModel.DataAnnotations;
using Nullean.Entities;
using Nullean.Plumb;

namespace Club.Web;

/// <summary>
/// A member of the club. The attributes are checked in the browser and on the server; the chain at the end is only known to the
/// server, and reaches the form through a live check.
/// </summary>
[Constraints]
public sealed partial record Member
{
	public int Id { get; init; }

	[Required(ErrorMessage = "Tell us your name.")]
	[StringLength(60, MinimumLength = 2, ErrorMessage = "A name is 2 to 60 characters.")]
	public string Name { get; init; } = "";

	[Required(ErrorMessage = "Pick a nickname.")]
	[RegularExpression("^[a-z0-9-]+$", ErrorMessage = "Lowercase letters, digits and dashes only.")]
	public string Nickname { get; init; } = "";

	[Required(ErrorMessage = "We need an email address.")]
	[EmailAddress(ErrorMessage = "That is not an email address.")]
	public string Email { get; init; } = "";

	// a new form starts at today, and the browser insists on a date
	[Required(ErrorMessage = "When did you join?")]
	public DateOnly Joined { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow);

	[UIHint("range")]
	[Range(0, 10, ErrorMessage = "Experience is 0 to 10.")]
	public int Experience { get; init; }

	[StringLength(500, ErrorMessage = "A bio is at most 500 characters.")]
	[DataType(DataType.MultilineText)]
	public string? Bio { get; init; }

	public IReadOnlyList<Instrument> Instruments { get; init; } = [];

	/// <summary>The service's to set: forms leave it out, and a body cannot change it.</summary>
	[Editable(false)]
	public bool Suspended { get; init; }

	public static readonly ConstraintSet<Member> Rules = Constraints<Member>
		.Define
		.Must(m => m.Nickname, nickname => nickname is not ("admin" or "club" or "everyone"), "That nickname is the club's own.")
		.Must(
			m => m.Nickname.Length == 0 || !m.Email.StartsWith(m.Nickname + "@", StringComparison.OrdinalIgnoreCase),
			"A nickname that is the start of your email address gives it away."
		)
		.Configure(rule => rule.Named("nickname-shows-email"));
}

[Constraints]
public sealed partial record Instrument
{
	[Required(ErrorMessage = "Which instrument?")]
	public string Name { get; init; } = "";

	[Range(0, 80, ErrorMessage = "Between 0 and 80 years.")]
	public int Years { get; init; }
}

/// <summary>A password is not a field of the member: it is set by an action with a record of its own, and never read back.</summary>
[Constraints]
public sealed partial record SetPassword
{
	[Required(ErrorMessage = "Choose a password.")]
	[StringLength(100, MinimumLength = 8, ErrorMessage = "A password is at least 8 characters.")]
	[DataType(DataType.Password)]
	public string Password { get; init; } = "";

	[Required(ErrorMessage = "Type it once more.")]
	[DataType(DataType.Password)]
	public string Repeat { get; init; } = "";

	public static readonly ConstraintSet<SetPassword> Rules = Constraints<SetPassword>
		.Define
		.Must(p => p.Repeat.Length == 0 || p.Repeat == p.Password, "The two passwords differ.")
		.Configure(rule => rule.Named("passwords-match"));
}

/// <summary>What a list of members may be sorted by: <c>?sort=-joined,name</c>.</summary>
public enum MemberField
{
	Name,
	Joined,
	Experience
}

/// <summary><c>/members?name=ada&amp;suspended=true&amp;sort=-joined&amp;limit=10&amp;total=true</c></summary>
[Constraints]
public sealed partial record MemberSearch
{
	public string? Name { get; init; }
	public bool Suspended { get; init; }

	/// <summary>None is the order they joined the club, by id.</summary>
	public Sort<MemberField> Sort { get; init; } = Sort<MemberField>.None;

	public int? Limit { get; init; }

	/// <summary>Counting is opt-in, as it is on a table that is not in memory.</summary>
	public bool Total { get; init; }

	/// <summary>A position, or the last id of the page before: digits. Anything else is a <c>400</c> naming <c>cursor</c>, not page one.</summary>
	[RegularExpression("^[0-9]{0,9}$", ErrorMessage = "A cursor is what a page sent as next.")]
	public string? Cursor { get; init; }
}
