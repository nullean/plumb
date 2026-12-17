using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

/// <summary>
/// One vertical slice over a domain record: <see cref="Configure"/> says which service call answers which operation.
/// Nothing is matched by name, and an operation that is not declared is not mapped.
/// </summary>
public abstract class Module<T, TId, TService> where T : class where TId : notnull where TService : class
{
	/// <summary>
	/// The route the module lives under. <c>[Module("/people")]</c> on the class sets it, and so does overriding this. The default is the
	/// plural of the entity's name: <c>Note</c> is <c>/notes</c>, <c>Person</c> is <c>/people</c>.
	/// </summary>
	protected internal virtual string Pattern =>
		(Attribute.GetCustomAttribute(GetType(), typeof(ModuleAttribute)) as ModuleAttribute)?.Pattern ?? ModuleNames.Pattern(typeof(T).Name);

	protected abstract void Configure(ModuleBuilder<T, TId, TService> f);

	internal ModuleBuilder<T, TId, TService> Build()
	{
		var builder = new ModuleBuilder<T, TId, TService>();
		Configure(builder);
		return builder;
	}
}

/// <summary>A slice with no entity (a landing page, a health check): it maps its own routes, the way a Carter module does.</summary>
public interface IModule
{
	void AddRoutes(IEndpointRouteBuilder app);
}

/// <summary>How the framework reads and stamps the id of a record. The generator writes it; it is not something to write by hand.</summary>
public sealed record EntityShape<T, TId>(Func<T, TId> Id, Func<T, TId, T> WithId, RouteKey<TId> Key);

/// <summary>Emitted by the generator, so a host can find the input types of a module declared in another project.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ActionInputAttribute(Type module, Type input) : Attribute
{
	public Type Module { get; } = module;
	public Type Input { get; } = input;
}

/// <summary>Emitted by the generator, so a host can find the query records of a module declared in another project.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class QueryInputAttribute(Type module, Type query) : Attribute
{
	public Type Module { get; } = module;
	public Type Query { get; } = query;
}

internal static class ModuleNames
{
	// kept in step with the generator, which computes the same name for the typed routes
	public static string Kebab(string name) =>
		string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

	// a trigger's name as an action's: SendBack and send_back are both send-back
	public static string Action(string trigger) => string.Join('-', trigger.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(Kebab));

	// words whose plural is not made by the rule, as the last word of a name: Person is /people, Child is /children
	private static readonly Dictionary<string, string> Irregular = new(StringComparer.Ordinal)
	{
		["person"] = "people",
		["man"] = "men",
		["woman"] = "women",
		["child"] = "children",
		["foot"] = "feet",
		["tooth"] = "teeth",
		["mouse"] = "mice",
		["goose"] = "geese",
		["ox"] = "oxen",
		["datum"] = "data",
		["criterion"] = "criteria",
		["analysis"] = "analyses",
		["index"] = "indices",
		["matrix"] = "matrices",
		["vertex"] = "vertices",
		["axis"] = "axes",
		["leaf"] = "leaves",
		["life"] = "lives",
		["knife"] = "knives",
		["half"] = "halves",
		["wolf"] = "wolves",
		["series"] = "series",
		["species"] = "species",
		["sheep"] = "sheep",
		["fish"] = "fish",
		["news"] = "news",
		["equipment"] = "equipment",
		["information"] = "information",
		["deer"] = "deer"
	};

	public static string Pattern(string entity)
	{
		var kebab = Kebab(entity);
		var cut = kebab.LastIndexOf('-') + 1;
		if (Irregular.TryGetValue(kebab[cut..], out var irregular))
			return "/" + kebab[..cut] + irregular;
		var plural = kebab.EndsWith('y') && kebab.Length > 1 && !"aeiou".Contains(kebab[^2])
			? kebab[..^1] + "ies"
			: kebab.EndsWith('s') || kebab.EndsWith('x') || kebab.EndsWith("ch", StringComparison.Ordinal) || kebab.EndsWith("sh", StringComparison.Ordinal)
				? kebab + "es"
				: kebab + "s";
		return "/" + plural;
	}
}

/// <summary>
/// The id of a resource there is one of (<c>/settings</c>, <c>/me</c>): <c>Module&lt;Settings, Singleton, SettingsService&gt;</c>. The entity needs
/// no <c>Id</c>, the item's routes are the module's own (<c>GET</c>, <c>PUT</c> and <c>PATCH /settings</c>, <c>POST /settings/{action}</c>), and
/// the service calls that take an id take a <see cref="Singleton"/>, which has nothing in it.
/// </summary>
public readonly record struct Singleton;
