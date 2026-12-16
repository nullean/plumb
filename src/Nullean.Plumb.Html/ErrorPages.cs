using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb.Html;

/// <summary>What <c>Common/ErrorPage.cshtml</c> is given: the status the browser is answered with, and words for it.</summary>
public sealed record ErrorModel(int Status, string Title, string Detail);

// A browser (Accept names text/html) that is answered 403, 404 or 500 with nothing at all gets a page in the app's layout, and an
// exception no one handled is a 500 page outside Development. Anything that wrote a body, and every client that does not ask for HTML,
// is left as it was.
internal static class ErrorPages
{
	public static async Task Serve(HttpContext context, RequestDelegate next)
	{
		if (!Wants(context.Request))
		{
			await next(context).ConfigureAwait(false);
			return;
		}
		try
		{
			await next(context).ConfigureAwait(false);
		}
		catch (Exception e) when (Catches(context, e))
		{
			context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb.Html.ErrorPages").LogError(e, "An unhandled exception.");
			context.Response.Clear();
			context.Response.StatusCode = StatusCodes.Status500InternalServerError;
		}
		var response = context.Response;
		if (response.HasStarted || response.ContentType is not null || response.ContentLength > 0 || Describe(response.StatusCode) is not { } model)
			return;
		try
		{
			await Write(context, model).ConfigureAwait(false);
		}
		catch (Exception) when (!response.HasStarted)
		{
			// a page that cannot be drawn is no reason to lose the status
			response.Clear();
			response.StatusCode = model.Status;
		}
	}

	// in Development the developer exception page says more than this can; a request that was given up on, or was bad, is no failure of the app's
	private static bool Catches(HttpContext context, Exception e) =>
		!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested &&
			e is not (OperationCanceledException or BadHttpRequestException) && context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() != true;

	private static ErrorModel? Describe(int status) => status switch
	{
		StatusCodes.Status403Forbidden => new(status, "Not allowed", "You may not see this page."),
		StatusCodes.Status404NotFound => new(status, "Page not found", "There is nothing at this address."),
		StatusCodes.Status500InternalServerError => new(status, "Something went wrong", "The server could not answer. Try again later."),
		_ => null
	};

	// a browser says so; a client that takes anything (*/*) is not asked to read a page
	private static bool Wants(HttpRequest request) =>
		request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && a.Quality != 0);

	private static async Task Write(HttpContext context, ErrorModel model)
	{
		var views = context.RequestServices.GetService<HtmlViews>();
		var page = views?.ErrorPage is { } own
			? await own(model, context).ConfigureAwait(false)
			: new PageView(new HtmlSlice(Default(model, context.Request.PathBase.Add("/").Value ?? "/")), model);
		await HtmlPages.Render(context, views, context.RequestServices.GetServices<IHeadContent>(), model.Title, page, model.Status).ConfigureAwait(false);
	}

	private static IHtmlContent Default(ErrorModel model, string home) =>
		new HtmlContentBuilder().AppendHtml(
			$"<main id=\"main\"><h1>{Markup.Encode(model.Title)}</h1><p>{Markup.Encode(model.Detail)}</p><p><a href=\"{Markup.Encode(home)}\">Home</a></p></main>"
		);
}

internal sealed class ErrorPagesFilter : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use(ErrorPages.Serve);
			next(app);
		};
}
