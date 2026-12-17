using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

// A request that no route took (404), or a route that does not take the method (405), is answered with nothing at all. This gives a
// client that accepts problem details the same shape a module route answers with. A response that already has a body, and a client that
// does not accept problem details (a browser, which the HTML package answers with a page), is left as it was.
internal sealed class StatusPagesFilter(PlumbOptions options) : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			if (!options.StatusPages)
			{
				next(app);
				return;
			}
			_ = app.UseStatusCodePages(WriteProblem);
			next(app);
		};

	private static async Task WriteProblem(StatusCodeContext context)
	{
		var http = context.HttpContext;
		if (http.RequestServices.GetService<IProblemDetailsService>() is not { } service)
			return;
		_ = await service.TryWriteAsync(new ProblemDetailsContext
		{
			HttpContext = http,
			ProblemDetails = new ProblemDetails { Status = http.Response.StatusCode }
		}).ConfigureAwait(false);
	}
}
