namespace Nullean.Plumb;

/// <summary>How long an instance of a service lives, for the service <c>AddModules()</c> registers.</summary>
public enum PlumbLifetime
{
	/// <summary>One instance per request. What <c>AddModules()</c> uses when a service says nothing.</summary>
	Scoped,

	/// <summary>One instance for the life of the app: for a service that keeps state, such as an in-memory store.</summary>
	Singleton,

	/// <summary>A new instance each time one is asked for.</summary>
	Transient,

	/// <summary>The app registers it itself: <c>AddModules()</c> neither registers it nor warns that it cannot.</summary>
	External
}

/// <summary>
/// States the lifetime of a service that <c>AddModules()</c> finds by reading a module's service and its constructors. Put it on the
/// class, or on an interface or base class to cover what implements it. Without it a service is scoped, and a scoped service that keeps
/// state in a collection field is a build warning (<c>PLMB018</c>), as is an interface with no single implementation (<c>PLMB017</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, Inherited = false)]
public sealed class PlumbServiceAttribute(PlumbLifetime lifetime) : Attribute
{
	public PlumbLifetime Lifetime { get; } = lifetime;
}
