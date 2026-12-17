using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

public sealed partial class InputAction<T, TInput, TId, TService>
{
	/// <summary>
	/// The action starts the job with its body, and answers <c>202 Accepted</c> without waiting. A job with no result (<see cref="ModuleBuilder{TService}.FireAndForget{TIn}(string)"/>)
	/// is answered with no <c>Location</c>: there is nothing to follow. The run is owned by the user who asked. See <see cref="JobStatusEndpoints.MapJobStatus"/>.
	/// </summary>
	public InputAction<T, TInput, TId, TService> Starts(JobKey<TInput> key) => Run(Start(key.Module, key.Name, follow: false, preferred: false));

	/// <summary>
	/// The action starts the job with its body, and answers <c>202 Accepted</c> with a <c>Location</c> that follows the run, and a <c>Retry-After</c>:
	/// <c>MapJobStatus()</c> answers there with its status, and once done redirects to its result.
	/// </summary>
	public InputAction<T, TInput, TId, TService> Starts<TOut>(JobKey<TInput, TOut> key) => Run(Start(key.Module, key.Name, follow: true, preferred: false));

	/// <inheritdoc cref="Starts{TOut}(JobKey{TInput, TOut})"/>
	public InputAction<T, TInput, TId, TService> Starts<TStatus, TOut>(JobKey<TInput, TStatus, TOut> key) =>
		Run(Start(key.Module, key.Name, follow: true, preferred: false));

	/// <summary>
	/// A request that sends <c>Prefer: respond-async</c> starts the job instead of calling <c>Use</c>, and is answered <c>202 Accepted</c> with
	/// <c>Preference-Applied: respond-async</c>. Any other request runs the call as before. Declare the call first.
	/// </summary>
	public InputAction<T, TInput, TId, TService> Async(JobKey<TInput> key) => Later(Start(key.Module, key.Name, follow: false, preferred: true));

	/// <inheritdoc cref="Async(JobKey{TInput})"/>
	public InputAction<T, TInput, TId, TService> Async<TOut>(JobKey<TInput, TOut> key) => Later(Start(key.Module, key.Name, follow: true, preferred: true));

	/// <inheritdoc cref="Async(JobKey{TInput})"/>
	public InputAction<T, TInput, TId, TService> Async<TStatus, TOut>(JobKey<TInput, TStatus, TOut> key) =>
		Later(Start(key.Module, key.Name, follow: true, preferred: true));

	private InputAction<T, TInput, TId, TService> Run(Func<TService, TId, TInput, RequestContext, ValueTask<object?>> start)
	{
		StartsJob = true;
		return Set(start);
	}

	private InputAction<T, TInput, TId, TService> Later(Func<TService, TId, TInput, RequestContext, ValueTask<object?>> start)
	{
		if (_call is null)
			throw new InvalidOperationException(
				$"The action '{Name}' declares Async before its call: give it Use or UseAsync first, which runs when the client does not prefer async."
			);
		_async = start;
		// the call still answers 200, so the description gains the 202 and keeps the rest
		Conventions.Add(endpoint => endpoint.Add(builder => builder.Metadata.Add(new ResponseDescription(null, StatusCodes.Status202Accepted))));
		return this;
	}

	// the job is found by its module and name when it starts, so a key that no module declares is an error with the names in it
	private static Func<TService, TId, TInput, RequestContext, ValueTask<object?>> Start(Type module, string name, bool follow, bool preferred) =>
		async (_, _, input, request) =>
		{
			var services = request.Services ?? throw new InvalidOperationException("An action can start a job only while it answers a request.");
			if (follow && services.GetService<JobStatusPaths>() is not { Base: not null })
				throw new InvalidOperationException(
					$"The job '{name}' is followed at the Location of the 202, and MapJobStatus() was never called: add app.MapJobStatus(\"/jobs\")."
				);
			var jobs = services.GetService<IJobs>() ??
				throw new InvalidOperationException($"The action starts the job '{name}', and AddJobs() was never called.");
			var run = await ((JobClient)jobs).StartBoxed(module, name, input, AsyncOperations.Owner(request.User), request.Cancellation).ConfigureAwait(false);
			return new JobStarted(run, follow, preferred);
		};
}
