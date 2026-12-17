using System.ComponentModel;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>
/// The modules a host exposes, when it says so: <c>AddModules(m => m.Add&lt;NotesModule&gt;())</c>. Without a list every module the
/// compilation can see is exposed, which is the default. With one, only these are: their routes, their place in the navigation,
/// and nothing else. A type that is not a module of this app is an error when the routes are mapped.
/// </summary>
public sealed class ModuleList
{
	internal HashSet<Type> Types { get; } = [];

	/// <summary>Exposes a module (a <c>Module&lt;T, TId, TService&gt;</c>), or a slice that implements <c>IModule</c>.</summary>
	public ModuleList Add<T>() where T : class
	{
		_ = Types.Add(typeof(T));
		return this;
	}

	/// <summary>Called by the generated <c>AddModules()</c>.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public bool Includes(Type module) => Types.Count == 0 || Types.Contains(module);

	/// <summary>Called by the generated <c>AddModules()</c>.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static ModuleList From(Action<ModuleList>? only)
	{
		var list = new ModuleList();
		only?.Invoke(list);
		return list;
	}

	internal bool IsExplicit => Types.Count > 0;
}

/// <summary>Tells the app at start when its modules were registered and their routes never mapped.</summary>
internal sealed class MappingCheck(PlumbOptions options, ILoggerFactory logs, IEnumerable<ServiceModuleRegistration> services) : IHostedService
{
	public Task StartAsync(CancellationToken cancellationToken)
	{
		var log = logs.CreateLogger("Nullean.Plumb");
		if (!options.Mapped)
			log.LogWarning("AddModules() was called but MapModules() never was: no module has a route. Call app.MapModules().");
		if (!options.JobsAdded && services.SelectMany(s => s.Module.Describe().Jobs).Any())
			log.LogWarning("A module declares jobs and AddJobs() was never called: no job runs. Call AddModules().AddJobs().");
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static partial class ModuleMapping
{
	/// <summary>Called by the generated <c>MapModules()</c>: which of the app's modules and slices the host chose.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static Func<Type, bool> Selection(IEndpointRouteBuilder app, params Type[] known)
	{
		var options = app.ServiceProvider.GetRequiredService<PlumbOptions>();
		options.Mapped = true;
		var list = options.Selected;
		if (list is not { IsExplicit: true })
			return _ => true;

		var unknown = list.Types.Where(t => !known.Contains(t)).Select(t => t.FullName).ToArray();
		if (unknown.Length > 0)
		{
			throw new InvalidOperationException(
				$"AddModules() lists {string.Join(", ", unknown)}, which {(unknown.Length == 1 ? "is not a module" : "are not modules")} this app can see. " +
					"A module is a class over Module<T, TId, TService>, or a slice that implements IModule, in this project or one it references."
			);
		}
		var log = app.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb");
		if (
			log is not null && log.IsEnabled(LogLevel.Information) &&
			known.Where(t => !list.Types.Contains(t)).Select(t => t.Name).ToArray() is { Length: > 0 } left
		)
			log.LogInformation("Modules this app can see and does not expose, as AddModules() lists the ones it does: {Modules}", string.Join(", ", left));
		return list.Types.Contains;
	}
}
