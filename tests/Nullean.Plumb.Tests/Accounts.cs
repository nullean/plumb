using System.ComponentModel.DataAnnotations;

namespace Nullean.Plumb.Tests;

public enum Plan
{
	Free,
	Team,
	Business
}

[Flags]
public enum Perk
{
	None = 0,
	Email = 1,
	Phone = 2,
	Post = 4,
	Everything = Email | Phone | Post
}

/// <summary>A type with an input of every kind an annotation picks.</summary>
public sealed record Account
{
	public int Id { get; init; }

	[DataType(DataType.EmailAddress)]
	public string Email { get; init; } = "";

	[DataType(DataType.Password), Required, MinLength(8)]
	public string Password { get; init; } = "";

	[DataType(DataType.Password)]
	public string? Pin { get; init; }

	// not text, so there is no input for it that would not show it
	[DataType(DataType.Password)]
	public int Code { get; init; }

	[DataType(DataType.Date)]
	public DateTime Born { get; init; }

	[DataType(DataType.Date)]
	public DateTime? Left { get; init; }

	[UIHint("range"), Range(0, 10)]
	public int Experience { get; init; }

	// a slider cannot say "no value"
	[UIHint("range"), Range(0, 10)]
	public int? Unsure { get; init; }

	[UIHint("radio")]
	public Plan Plan { get; init; } = Plan.Team;

	[UIHint("radio")]
	public Plan? Fallback { get; init; }

	public Perk Contact { get; init; } = Perk.Email;

	public Perk? Extra { get; init; }

	[AllowedValues("books", "music", "film")]
	public string[] Interests { get; init; } = ["music"];
}

public sealed class AccountStore
{
	public Account Stored { get; set; } = new()
	{
		Id = 1,
		Email = "ada@example.test",
		Password = "correct horse",
		Pin = "1234",
		Code = 99,
		Born = new(1990, 3, 4, 13, 45, 0),
		Experience = 7,
	};
}

public sealed class AccountsModule : Module<Account, int, AccountStore>
{
	protected override void Configure(ModuleBuilder<Account, int, AccountStore> f)
	{
		f.List.Use(accounts => [accounts.Stored]);
		f.Show.Use((accounts, id) => id == accounts.Stored.Id ? accounts.Stored : null);
		f.Create.Use((accounts, account) => accounts.Stored = account with { Id = 2 });
		f.Update.Use((accounts, _, account) => accounts.Stored = account);
	}
}
