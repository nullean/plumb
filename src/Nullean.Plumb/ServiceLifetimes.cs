using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb;

/// <summary>
/// Stops the app at start when a singleton takes a scoped service: <c>AddModules()</c> registers what the modules need as scoped, so a
/// singleton of the app's that takes one keeps a single request's instance for good. The framework checks this only in
/// <c>Development</c>.
/// </summary>
internal sealed class ServiceLifetimeCheck(IServiceCollection services, IHostEnvironment environment) : IHostedService
{
	// what the container says of a singleton that takes a scoped service; it names both types
	private const string Mismatch = "Cannot consume scoped service";

	public Task StartAsync(CancellationToken cancellationToken)
	{
		// in Development the host builds its container with these checks on, and has stopped already
		if (!environment.IsDevelopment())
			Check(services);
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	internal static void Check(IServiceCollection services)
	{
		try
		{
			// validation looks at constructors and creates nothing, so no service starts and no factory runs
			using var _ = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
		}
		catch (AggregateException e)
		{
			// anything else it finds (a service nothing can build) is the app's own matter, and is left to fail when it is asked for
			var mismatches = e.InnerExceptions.Where(i => i.Message.Contains(Mismatch, StringComparison.Ordinal)).Select(i => "  - " + i.Message).ToArray();
			if (mismatches.Length > 0)
			{
				throw new InvalidOperationException(
					"A singleton takes a scoped service, which it would keep from the first request on:\n" + string.Join('\n', mismatches) +
						"\nAddModules() registers the services of the modules, and what they take, as scoped. Register what the singleton takes as a singleton " +
						"(AddSingleton before AddModules(), which leaves a service that is there alone), or register the singleton as scoped."
				);
			}
		}
	}
}
