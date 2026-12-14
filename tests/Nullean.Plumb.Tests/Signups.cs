using System.ComponentModel.DataAnnotations;

namespace Nullean.Plumb.Tests;

public sealed record Sponsor
{
	[Required]
	public string Name { get; init; } = "";
}

public sealed record Referee
{
	[Required, StringLength(40)]
	public string Name { get; init; } = "";
}

/// <summary>A type whose annotations a browser can check.</summary>
public sealed record Signup
{
	public int Id { get; init; }

	[Required, StringLength(20, MinimumLength = 2)]
	public string Nickname { get; init; } = "";

	[RegularExpression("[a-z_-]+")]
	public string? Handle { get; init; }

	// no browser reads \w as .NET does
	[RegularExpression(@"\w+")]
	public string? Motto { get; init; }

	[Range(1, 5)]
	public int Rating { get; init; } = 3;

	[Range(0.5, 9.5)]
	public int Seats { get; init; } = 1;

	[Range(0.5, 9.5)]
	public decimal Hours { get; init; } = 1;

	[Required(AllowEmptyStrings = true), MaxLength(100)]
	public string Note { get; init; } = "";

	[Required]
	public bool Agreed { get; init; }

	public Sponsor? Sponsor { get; init; }

	public IReadOnlyList<Referee> Referees { get; init; } = [];
}

public sealed class SignupStore
{
	public Signup Stored { get; set; } = new() { Id = 1, Nickname = "ada", Referees = [new() { Name = "Grace" }] };
}

public sealed class SignupsModule : Module<Signup, int, SignupStore>
{
	protected override void Configure(ModuleBuilder<Signup, int, SignupStore> f)
	{
		f.Show.Use((signups, id) => id == signups.Stored.Id ? signups.Stored : null);
		f.Create.Use((signups, signup) => signups.Stored = signup with { Id = 2 });
		f.Update.Use((signups, _, signup) => signups.Stored = signup);
	}
}
