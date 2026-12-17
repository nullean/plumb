using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

/// <summary>A resource there is one of: no id, no list.</summary>
[Constraints]
public sealed partial record Prefs
{
	[Required(ErrorMessage = "Pick a theme.")]
	public string Theme { get; init; } = "light";

	public int PageSize { get; init; } = 20;

	[Editable(false)]
	public int Version { get; init; } = 1;
}

public sealed class PrefsStore
{
	public Prefs Current { get; private set; } = new();

	public Prefs Get() => Current;

	public Prefs Save(Prefs next) => Current = next with { Version = Current.Version + 1 };

	public void Reset() => Current = new Prefs { Theme = Current.Theme };
}

[Module("/prefs")]
public sealed class PrefsModule : Module<Prefs, Singleton, PrefsStore>
{
	protected override void Configure(ModuleBuilder<Prefs, Singleton, PrefsStore> f)
	{
		f.Version(p => p.Version.ToString());
		f.Show.Use((s, _) => s.Get());
		f.Update.Use((s, _, prefs) => s.Save(prefs));
		f.Action("reset").Use((s, _) => s.Reset());
	}
}
