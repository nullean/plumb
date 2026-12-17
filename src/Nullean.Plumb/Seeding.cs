using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

// what each module that said `f.Seed(...)` creates, found by app.SeedAsync()
internal sealed class SeedSources
{
	public ConcurrentQueue<(string Module, Func<IServiceProvider, CancellationToken, Task<int>> Run)> Sources { get; } = [];
}

public static class SeedExtensions
{
	/// <summary>
	/// In Development, creates the rows each module asked for with <c>f.Seed(count, make)</c>, through the module's own <c>Create</c> call, so the
	/// service runs, after the entity's rules have checked each one: a seed that breaks a rule stops with the rule's message. Anywhere else it
	/// does nothing and returns 0. Call it once the app is built, before <c>Run()</c>; it checks no policy, since nobody is signed in.
	/// </summary>
	public static async Task<int> SeedAsync(this IHost app, CancellationToken cancellation = default)
	{
		if (!app.Services.GetRequiredService<IHostEnvironment>().IsDevelopment())
			return 0;
		var total = 0;
		var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Nullean.Plumb");
		foreach (var (module, run) in app.Services.GetRequiredService<SeedSources>().Sources)
		{
			await using var scope = app.Services.CreateAsyncScope();
			var made = await run(scope.ServiceProvider, cancellation).ConfigureAwait(false);
			if (log.IsEnabled(LogLevel.Information))
				log.LogInformation("Seeded {Count} for {Module}", made, module);
			total += made;
		}
		return total;
	}
}

public sealed partial class ModuleBuilder<T, TId, TService>
{
	internal int SeedCount;
	internal Func<int, T>? SeedMake;

	/// <summary>
	/// Rows for a new development database: <paramref name="make"/> is called with 0 up to <paramref name="count"/> - 1 and each result is created
	/// when the app calls <c>SeedAsync()</c>. Make the value from the index and the same rows come every time; a CsCheck <c>Gen</c> sampled with a
	/// seed from the index does that for plausible data.
	/// </summary>
	public void Seed(int count, Func<int, T> make)
	{
		SeedCount = count;
		SeedMake = make;
	}
}

internal static class Seeding
{
	public static async Task<int> Run<T, TService>(
		IServiceProvider services,
		int count,
		Func<int, T> make,
		Func<TService, T, RequestContext, ValueTask<object?>> create,
		CancellationToken cancellation
	) where T : class where TService : class
	{
		var service = services.GetRequiredService<TService>();
		var set = services.GetService<ConstraintSet<T>>();
		var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
		var request = new RequestContext(new ClaimsPrincipal(new ClaimsIdentity()), time, cancellation) { Services = services };
		for (var i = 0; i < count; i++)
		{
			var item = make(i);
			if (set?.Validate(item, time).Where(v => v.Severity == Severity.Error).Select(v => v.Message).ToArray() is { Length: > 0 } broken)
				throw new InvalidOperationException($"The seed {i} of {typeof(T).Name} breaks a rule: {string.Join(" ", broken)}");
			_ = await create(service, item, request).ConfigureAwait(false);
		}
		return count;
	}
}
