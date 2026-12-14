using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>The ProblemDetails the framework answers with, written through <see cref="IProblemDetailsService"/> so the app can customise them.</summary>
public static class Problems
{
	/// <summary>A violation whose <see cref="Violation.ConstraintId"/> is this is a 409: a service needs no HTTP type to say two changes collided.</summary>
	public const string Conflict = "conflict";

	/// <summary>409 for a conflict, otherwise <paramref name="status"/>.</summary>
	public static int Status(IReadOnlyList<Violation> violations, int status) =>
		violations.Any(v => v.ConstraintId == Conflict) ? StatusCodes.Status409Conflict : status;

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
