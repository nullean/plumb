using System.ComponentModel;

namespace Nullean.Plumb.Html;

/// <summary>
/// The generator writes this into a library that has pages, so the app's <c>AddHtml()</c> finds them. <paramref name="registration"/> has
/// <c>AddServices</c> and <c>AddViews</c>; <paramref name="pages"/> name what it adds, so two libraries adding one page is found at compile time.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PlumbViewsAttribute(Type registration, params string[] pages) : Attribute
{
	public Type Registration { get; } = registration;
	public IReadOnlyList<string> Pages { get; } = pages;
}
