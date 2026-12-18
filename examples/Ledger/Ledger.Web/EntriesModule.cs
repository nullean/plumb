using Nullean.Plumb;

namespace Ledger.Web;

/// <summary>The module over the store: list, show, create, replace (with a version, so a stale write is a 412) and delete. Nothing in it knows it is SQL.</summary>
public sealed class EntriesModule : Module<Entry, int, EntryStore>
{
	protected override void Configure(ModuleBuilder<Entry, int, EntryStore> f)
	{
		f.Version(e => e.Version);
		f.List.Use(s => s.All());
		f.Show.Use((s, id) => s.Find(id));
		f.Create.Use((s, entry) => s.Add(entry));
		f.Update.UseResult((s, id, entry, request) => s.Replace(id, entry, request.ExpectedVersion));
		f.Delete.Use((s, id) => s.Remove(id));
	}
}
