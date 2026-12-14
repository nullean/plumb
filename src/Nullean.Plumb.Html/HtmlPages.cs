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

	// htmx asking for a part of the page gets the fragment; a boosted navigation is a whole page like any other
	internal static Task Render(HttpContext context, HtmlViews? views, IEnumerable<IHeadContent> head, string title, RazorSlice body, int status)
	{
		context.Response.Headers.Append("Vary", "HX-Request");
		var headers = context.Request.Headers;
		var fragment = headers["HX-Request"] != StringValues.Empty && headers["HX-Boosted"] == StringValues.Empty;
		if (Flash.Take(context) is { Count: > 0 } notices)
			body = new NoticedSlice(notices, body);
		if (fragment)
			return Results.RazorSlice(body, status).ExecuteAsync(context);
		var page = WithHead(context, head, new Page(title, body));
		return Results.RazorSlice(views?.Layout?.Invoke(page) ?? new DefaultLayout(page), status).ExecuteAsync(context);
	}

	private static Page WithHead(HttpContext context, IEnumerable<IHeadContent> head, Page page)
	{
		var content = new HtmlContentBuilder().AppendHtml(page.Head);
		foreach (var more in head)
			_ = content.AppendHtml(more.Render(context));
		return page with { Head = content };
	}
}
