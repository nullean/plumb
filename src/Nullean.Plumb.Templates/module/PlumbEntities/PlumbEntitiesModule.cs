using Nullean.Plumb;

namespace PlumbNamespace.PlumbEntities;

/// <summary>Everything the PlumbEntities slice does, in one place. The route is written out here; without <c>[Module]</c> it would come from the record's name.</summary>
[Module("/plumb-route")]
public sealed class PlumbEntitiesModule : Module<PlumbEntity, PlumbId, PlumbEntityService>
{
	protected override void Configure(ModuleBuilder<PlumbEntity, PlumbId, PlumbEntityService> f)
	{
		f.List.Use(items => items.All());
		f.Show.Use((items, id) => items.Find(id));
		f.Create.Use((items, item) => items.Add(item));
		f.Update.Use((items, id, item) => items.Replace(id, item));
		f.Delete.Use((items, id) => items.Remove(id));
	}
}
