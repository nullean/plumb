namespace Nullean.Plumb;

/// <summary>
/// The route a module lives under, when the plural of its entity's name is not it: <c>[Module("/people")]</c>. A pattern may carry
/// parameters of a parent (<c>/teams/{teamId}/members</c>). The route is read at build time for the typed routes, so it has to be a
/// literal.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ModuleAttribute(string pattern) : Attribute
{
	public string Pattern { get; } = pattern;
}
