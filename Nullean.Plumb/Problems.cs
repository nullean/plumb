using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>The ProblemDetails the framework answers with, written through <see cref="IProblemDetailsService"/> so the app can customise them.</summary>
public static class Problems
{
	public static ProblemDetails Of(int status, string title, string? detail = null) => new() { Status = status, Title = title, Detail = detail };

	public static ProblemDetails BadRequest(string title, string? detail) => Of(StatusCodes.Status400BadRequest, title, detail);

	public static HttpValidationProblemDetails Validation(IDictionary<string, string[]> errors) =>
		new(errors) { Status = StatusCodes.Status400BadRequest, Title = "One or more validation errors occurred." };

	public static async Task WriteAsync(HttpContext context, ProblemDetails problem)
	{
		context.Response.StatusCode = problem.Status ?? StatusCodes.Status400BadRequest;
		var service = context.RequestServices.GetService<IProblemDetailsService>();
		if (
			service is not null && await service.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(
				false
			)
		)
			return;
		// the service declines when Accept does not allow problem+json (a 406 is exactly that): say it anyway
		await Results.Problem(problem).ExecuteAsync(context).ConfigureAwait(false);
	}
}
