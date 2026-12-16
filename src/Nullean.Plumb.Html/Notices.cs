using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RazorSlices;

namespace Nullean.Plumb.Html;

// The messages waiting to be written into the page being rendered. Whoever gets there first writes them, so they show once:
// a root layout that asks with PlumbNotices(), or else the page itself.
internal static class Notices
{
	private static readonly object Key = new();
	private static readonly object Placed = new();

	public static bool Any(HttpContext context) => context.Items.ContainsKey(Key);

	public static void Add(HttpContext context, IReadOnlyList<string> messages)
	{
		if (messages.Count == 0)
			return;
		if (context.Items[Key] is not List<IReadOnlyList<string>> groups)
			context.Items[Key] = groups = [];
		groups.Add(messages);
	}

	/// <summary>
	/// With htmx the messages sit in an element a later answer can fill, and there is one of it however many ask.
	/// </summary>
	public static IHtmlContent Take(HttpContext context)
	{
		if (context.RequestServices.GetService<HtmxOptions>() is null)
			return Waiting(context);
		var fragment = HtmlPages.IsFragment(context.Request);
		var stays = InPlace.Asked(context);
		// any other fragment goes into a page that has the element already
		if (fragment && !stays)
			return Waiting(context);
		if (context.Items.ContainsKey(Placed))
			return HtmlString.Empty;
		context.Items[Placed] = true;
		return Markup.NoticeArea(Waiting(context), outOfBand: stays);
	}

	private static IHtmlContent Waiting(HttpContext context)
	{
		if (context.Items[Key] is not List<IReadOnlyList<string>> groups)
			return HtmlString.Empty;
		_ = context.Items.Remove(Key);
		var html = new HtmlContentBuilder();
		foreach (var messages in groups)
			_ = html.AppendHtml(Markup.Notices(messages));
		return html;
	}
}

/// <summary>
/// What a layout a page declares itself (<c>IUsesLayout</c>) needs from Plumb, having no <see cref="Page"/> to ask. Call both once, in the
/// outermost one.
/// </summary>
public static class LayoutSlices
{
	/// <summary>What <c>@Model.Head</c> writes in <c>Common/Layout.cshtml</c>: what htmx needs, and every <see cref="IHeadContent"/>.</summary>
	public static IHtmlContent PlumbHead(this RazorSlice slice) =>
		slice.HttpContext is { } context ? HtmlPages.Head(context, context.RequestServices.GetServices<IHeadContent>()) : Page.Htmx;

	/// <summary>
	/// Plumb's default styles, for a layout of your own that wants them; nothing after <c>WithoutDefaultStyles()</c>. Put it before
	/// your own stylesheet or after, your rules win either way. A <c>&lt;link&gt;</c> to a file Plumb serves, so a policy of
	/// <c>style-src 'self'</c> allows it.
	/// </summary>
	public static IHtmlContent PlumbStyles(this RazorSlice slice) =>
		slice.HttpContext?.RequestServices.GetService<NoDefaultStyles>() is null ? Styles.Link(slice.HttpContext) : HtmlString.Empty;

	/// <summary>
	/// A link to each module of the app that has a list, for a layout to render in its own markup; the one the request is in is
	/// <see cref="NavItem.Current"/>. Order, title and hiding: <see cref="NavAttribute"/>. Empty without <c>AddModules()</c>.
	/// </summary>
	public static IReadOnlyList<NavItem> PlumbNav(this RazorSlice slice) =>
		slice.HttpContext is { } context && context.RequestServices.GetService<Navigation>() is { } navigation ? navigation.Items(context) : [];

	/// <summary>
	/// The way down to this page, as links: the module's list and, for a module under another record, that module's list and the record.
	/// Pass <paramref name="page"/>, the page's title, to end with a link to the page itself. Empty on a page no module answered.
	/// </summary>
	public static IReadOnlyList<NavItem> PlumbBreadcrumbs(this RazorSlice slice, string? page = null) =>
		slice.HttpContext is { } context && context.RequestServices.GetService<Navigation>() is { } navigation ? navigation.Breadcrumbs(context, page) : [];

	/// <summary>
	/// What a change before this page warned about, and a form's warnings. A page that declares its own layout shows them only where its layouts
	/// say <c>@this.PlumbNotices()</c>. Any other page shows them by itself.
	/// </summary>
	public static IHtmlContent PlumbNotices(this RazorSlice slice) => slice.HttpContext is { } context ? Notices.Take(context) : HtmlString.Empty;
}
