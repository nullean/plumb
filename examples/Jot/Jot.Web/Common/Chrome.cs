using Nullean.Plumb.Html;

namespace Jot.Web.Common;

public sealed record NavItem(string Text, string Href, bool Current);

/// <summary>What the outermost layout needs on every page.</summary>
public record ChromeModel(string Title, IReadOnlyList<NavItem> Nav);

/// <summary>The one place the chrome is built, for the view composers and the layout composer alike.</summary>
public sealed class Chrome
{
	public ChromeModel For(HttpContext context, string title) => new(title, [new("Notes", "/notes", context.Request.Path.StartsWithSegments("/notes"))]);
}

public sealed record ShellView(Page Page, ChromeModel Chrome);

/// <summary>Builds the model of <c>Common/Layout.cshtml</c>, which is around the default and error pages.</summary>
public sealed class ShellComposer(Chrome chrome) : ILayoutComposer<ShellView>
{
	public ValueTask<ShellView> Compose(Page page, HttpContext context) => new(new ShellView(page, chrome.For(context, page.Title)));
}
