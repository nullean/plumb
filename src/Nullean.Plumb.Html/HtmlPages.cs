using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using RazorSlices;

namespace Nullean.Plumb.Html;

public static class HtmlPages
{
	/// <summary>
	/// Answers with a page of your own the way a module's pages are answered: in the app's layout, or as the fragment htmx asked for.
	/// </summary>
	public static Task WriteHtmlPageAsync(this HttpContext context, string title, IHtmlContent body, int status = StatusCodes.Status200OK) =>
		Render(
			context,
			context.RequestServices.GetService<HtmlViews>(),
			context.RequestServices.GetServices<IHeadContent>(),
			title,
			new PageView(new HtmlSlice(body), null),
			status
		);

	// htmx asking for a part of the page gets the fragment; a boosted navigation is a whole page like any other. A page that declares
	// layouts of its own is rendered in those, and in none of ours.
	internal static async Task Render(
		HttpContext context,
		HtmlViews? views,
		IEnumerable<IHeadContent> head,
		string title,
		PageView view,
		int status,
		IReadOnlyList<string>? warnings = null
	)
	{
		context.Response.Headers.Append("Vary", "HX-Request");
		var fragment = IsFragment(context.Request);
		// taken here, before the response starts, because taking them deletes their cookie
		Notices.Add(context, Flash.Take(context));
		Notices.Add(context, warnings ?? []);
		var body = view.Slice;
		var page = fragment ? new PartialSlice(body) : body is IUsesLayout ? body : await Wrap(context, views, head, title, view, status).ConfigureAwait(false);
		await Results.RazorSlice(page, status).ExecuteAsync(context).ConfigureAwait(false);
	}

	private static async ValueTask<RazorSlice> Wrap(
		HttpContext context,
		HtmlViews? views,
		IEnumerable<IHeadContent> head,
		string title,
		PageView view,
		int status
	)
	{
		var module = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>()?.Module;
		var meta = (view.Model as IHasPageMeta)?.Meta;
		var enhanced = context.RequestServices.GetService<HtmxOptions>() is not null;
		var page = new Page(meta?.Title is { Length: > 0 } own ? own : title, Notices.Any(context) || enhanced ? new PartialSlice(view.Slice) : view.Slice)
		{
			Head = Head(context, head, meta),
			Model = view.Model,
			Module = module,
			Status = status
		};
		return views?.LayoutOf(module) is { } layout ? await layout(page, context).ConfigureAwait(false) : new DefaultLayout(page);
	}

	// htmx restoring a page it no longer has asks for the whole of it
	internal static bool IsFragment(HttpRequest request) =>
		request.Headers.ContainsKey("HX-Request") && !request.Headers.ContainsKey("HX-Boosted") && !request.Headers.ContainsKey("HX-History-Restore-Request");

	// what goes in every page's <head>, for this request
	internal static IHtmlContent Head(HttpContext context, IEnumerable<IHeadContent> head, PageMeta? meta = null)
	{
		var content = new HtmlContentBuilder().AppendHtml(Page.Htmx);
		if (meta is not null)
			_ = content.AppendHtml(meta.Render());
		foreach (var more in head)
			_ = content.AppendHtml(more.Render(context));
		return content;
	}
}
