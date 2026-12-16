using Nullean.Plumb.Html;

namespace Jot.Web.Common;

/// <summary>What the outermost layout needs on every page. Its navigation is Plumb's: <c>this.PlumbNav()</c>.</summary>
public record ChromeModel(string Title);

public sealed record ShellView(Page Page, ChromeModel Chrome);

/// <summary>Builds the model of <c>Common/Layout.cshtml</c>, which is around the default and error pages.</summary>
public sealed class ShellComposer : ILayoutComposer<ShellView>
{
	public ValueTask<ShellView> Compose(Page page, HttpContext context) => new(new ShellView(page, new ChromeModel(page.Title)));
}
