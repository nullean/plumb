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
			new HtmlSlice(body),
			status
		);

	// htmx asking for a part of the page gets the fragment; a boosted navigation is a whole page like any other. A page that declares
	// layouts of its own is rendered in those, and in none of ours.
	internal static Task Render(
		HttpContext context,
		HtmlViews? views,
		IEnumerable<IHeadContent> head,
		string title,
		RazorSlice body,
		int status,
		IReadOnlyList<string>? warnings = null
	)
	{
		context.Response.Headers.Append("Vary", "HX-Request");
		var headers = context.Request.Headers;
		var fragment = headers["HX-Request"] != StringValues.Empty && headers["HX-Boosted"] == StringValues.Empty;
		// taken here, before the response starts, because taking them deletes their cookie
		Notices.Add(context, Flash.Take(context));
		Notices.Add(context, warnings ?? []);
		var page = fragment ? new PartialSlice(body) : body is IUsesLayout ? body : Wrap(context, views, head, title, body);
		return Results.RazorSlice(page, status).ExecuteAsync(context);
	}

	private static RazorSlice Wrap(HttpContext context, HtmlViews? views, IEnumerable<IHeadContent> head, string title, RazorSlice body)
	{
		var page = new Page(title, Notices.Any(context) ? new PartialSlice(body) : body) { Head = Head(context, head) };
		var module = context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>()?.Module;
		return views?.Wrap(module, page) ?? new DefaultLayout(page);
	}

	// what goes in every page's <head>, for this request
	internal static IHtmlContent Head(HttpContext context, IEnumerable<IHeadContent> head)
	{
		var content = new HtmlContentBuilder().AppendHtml(Page.Htmx);
		foreach (var more in head)
			_ = content.AppendHtml(more.Render(context));
		return content;
	}
}
