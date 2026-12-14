using Microsoft.AspNetCore.Http;
using Nullean.Plumb;
using Nullean.Plumb.Html;

namespace Fixtures.Views.Leaflets;

public sealed record Leaflet
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed class LeafletService
{
	private readonly Leaflet[] _leaflets = [new() { Id = 1, Name = "Welcome" }];

	public IReadOnlyList<Leaflet> All() => _leaflets;

	public Leaflet? Find(int id) => Array.Find(_leaflets, l => l.Id == id);
}

/// <summary>A module that comes with its pages, as a documentation or API explorer library does.</summary>
public sealed class LeafletsModule : Module<Leaflet, int, LeafletService>
{
	protected override void Configure(ModuleBuilder<Leaflet, int, LeafletService> f)
	{
		f.List.Use(s => s.All());
		f.Show.Use((s, id) => s.Find(id));
	}
}

public sealed record LeafletShow(string Name, SectionModel Layout);

public sealed class LeafletShowComposer : IViewComposer<ShowModel<Leaflet>, LeafletShow>
{
	public ValueTask<LeafletShow> Compose(ShowModel<Leaflet> model, HttpContext context) =>
		new(new LeafletShow(model.Item.Name, new SectionModel(model.Item.Name, "leaflets")));
}

public sealed record LeafletShell(Page Page);

public sealed class LeafletShellComposer : ILayoutComposer<LeafletsModule, LeafletShell>
{
	public ValueTask<LeafletShell> Compose(Page page, HttpContext context) => new(new LeafletShell(page));
}
