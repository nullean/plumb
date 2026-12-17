using System.ComponentModel.DataAnnotations;

namespace Nullean.Plumb.Tests;

public sealed record Profile
{
	public int Id { get; init; }

	[Display(Order = 2)]
	public string Zeta { get; init; } = "";

	[Display(Order = 1)]
	public string Alpha { get; init; } = "";

	[Display(Name = "Nickname", Description = "What others see: <b>keep it short</b> & friendly.", Prompt = "ada", GroupName = "Contact")]
	public string Nick { get; init; } = "";

	[EmailAddress]
	[Display(Prompt = "you@example.test", GroupName = "Contact")]
	public string Mail { get; init; } = "";

	[Display(Description = "Shown on your page.")]
	public string Bio { get; init; } = "";

	public string Plain { get; init; } = "";

	[Display(Description = "Pick one.", GroupName = "Taste")]
	[AllowedValues("tea", "coffee")]
	public IReadOnlyList<string> Drink { get; init; } = ["tea"];
}

public sealed class ProfileStore
{
	public Profile? Find(int id) => id == 1 ? new Profile { Id = 1 } : null;
}

public sealed class ProfilesModule : Module<Profile, int, ProfileStore>
{
	protected override void Configure(ModuleBuilder<Profile, int, ProfileStore> f)
	{
		f.Show.Use((s, id) => s.Find(id));
		f.Update.UseResult((_, _, profile, _) => new Nullean.Entities.Result<Profile>.Ok(profile));
	}
}
