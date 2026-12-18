namespace Nullean.Plumb.Tests;

public sealed record Parchment
{
	public int Id { get; init; }

	public string Tenant { get; init; } = "";

	public string Text { get; init; } = "";
}

public sealed class ParchmentStore
{
	private readonly List<Parchment> _all =
	[
		new Parchment { Id = 1, Tenant = "acme", Text = "Acme's" },
		new Parchment { Id = 2, Tenant = "globex", Text = "Globex's" }
	];

	public IReadOnlyList<Parchment> All(string? tenant) => [.. _all.Where(f => f.Tenant == tenant)];

	public Parchment? Find(int id, string? tenant) => _all.FirstOrDefault(f => f.Id == id && f.Tenant == tenant);

	public int Created { get; private set; }

	public Parchment Add(Parchment folio, string? tenant)
	{
		Created++;
		var added = folio with { Id = _all.Count + 1, Tenant = tenant ?? "" };
		_all.Add(added);
		return added;
	}
}

/// <summary>What a service does with the tenant it is given: only ever its own rows, and nothing at all for another's.</summary>
[GenerateClient]
public sealed class ParchmentsModule : Module<Parchment, int, ParchmentStore>
{
	protected override void Configure(ModuleBuilder<Parchment, int, ParchmentStore> f)
	{
		f.List.Use((s, request) => s.All(request.Tenant));
		f.Show.Use((s, id, request) => s.Find(id, request.Tenant));
		f.Create.Use((s, folio, request) => s.Add(folio, request.Tenant)).Idempotent();
		f.Events.Changes();
	}
}
