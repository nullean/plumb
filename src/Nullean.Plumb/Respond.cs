using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>For your own handlers: the same negotiated answers the conventional operations give.</summary>
public static class Respond
{
	public static IResult Deleted() => new Negotiated(c => c.Write(new Reply<object>.Removed(c.ModulePath)));

	public static IResult NotFound() => new Negotiated(c => c.Write(new Reply<object>.Failed(Problems.Of(StatusCodes.Status404NotFound, "Not found."))));

	/// <summary>204 for a client; a browser goes back to the module's list.</summary>
	public static IResult Done() => new Negotiated(c => c.Write(new Reply<object>.Changed(null, c.ModulePath, [])));

	/// <summary>
	/// 202 for a job that was started: <paramref name="status"/> is where to follow it (the route of <c>MapJobStatus</c> with the run's id), when it can be
	/// followed. A browser is sent to <paramref name="status"/>, or back to the module's list.
	/// </summary>
	public static IResult Accepted(JobRunId id, string? status = null) =>
		new Negotiated(c => c.Write(new Reply<object>.Accepted(id, status, c.ModulePath, false)));

	public static IResult Item<T>(T item) where T : class => new Negotiated(c => c.Write(new Reply<T>.Shown(item)));

	private readonly struct Target(HttpContext context, IRepresentation representation)
	{
		public string ModulePath => context.GetEndpoint()?.Metadata.GetMetadata<ModuleEndpoint>()?.Path(context) ?? (context.Request.PathBase + "/");

		public Task Write<T>(Reply<T> reply) where T : class => representation.WriteAsync(context, reply);
	}

	private sealed class Negotiated(Func<Target, Task> write) : IResult
	{
		public Task ExecuteAsync(HttpContext httpContext)
		{
			var offered = httpContext.RequestServices.GetServices<IRepresentation>().ToArray();
			return Negotiation.Pick(httpContext.Request, offered) is { } representation
				? write(new Target(httpContext, representation))
				: Problems.WriteAsync(httpContext, Problems.Of(StatusCodes.Status406NotAcceptable, "Not acceptable."));
		}
	}
}
