using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>What <c>AddModules()</c> returns: the host says here how its modules are exposed.</summary>
public sealed partial class PlumbBuilder
{
	private readonly PlumbOptions _options;

	private PlumbBuilder(IServiceCollection services, PlumbOptions options)
	{
		Services = services;
		_options = options;
	}

	public IServiceCollection Services { get; }

	/// <summary>Called by the generated <c>AddModules()</c>.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static PlumbBuilder Create(IServiceCollection services, ModuleList? selection = null)
	{
		var options = services.Select(d => d.ServiceType == typeof(PlumbOptions) ? d.ImplementationInstance as PlumbOptions : null).FirstOrDefault(
			o => o is not null
		);
		if (options is null)
		{
			options = new PlumbOptions();
			services.AddSingleton(options);
			services.AddSingleton<ModulePaths>();
			services.AddSingleton(provider => new Navigation(provider.GetRequiredService<ModulePaths>(), provider.GetServices<NavEntry>()));
			services.AddSingleton<DescribedTypes>();
			services.AddSingleton<SitemapSources>();
			services.AddSingleton<ChangeFeeds>();
			services.AddSingleton<SeedSources>();
			services.AddSingleton<PersonalDataSources>();
			_ = services.AddOutputCache();
			services.TryAddEnumerable(ServiceDescriptor.Singleton<IRepresentation, AtomRepresentation>());
			services.AddProblemDetails();
			services.AddSingleton<IStartupFilter>(new FormatsFilter(options));
			services.AddSingleton<IStartupFilter>(new StatusPagesFilter(options));
			services.AddSingleton<IStartupFilter>(new SecurityHeadersFilter(options));
			services.AddSingleton<IStartupFilter>(new ServerTimingFilter(options));
			// the app's singletons are all registered by the time the host starts, so the check waits for that
			services.AddSingleton<IHostedService>(
				sp => new MappingCheck(options, sp.GetRequiredService<ILoggerFactory>(), sp.GetServices<ServiceModuleRegistration>())
			);
			services.AddSingleton<IHostedService>(
				sp => new RouteTable(sp, sp.GetService<IHostEnvironment>(), sp.GetService<IHostApplicationLifetime>(), sp.GetRequiredService<ILoggerFactory>())
			);
			services.AddSingleton<IHostedService>(sp => new ServiceLifetimeCheck(services, sp.GetRequiredService<IHostEnvironment>()));
			AdaptChallenges(services);
			// appended after the app's own configuration, so replacing the resolver does not lose the problem types
			services.PostConfigure<JsonOptions>(o => o.SerializerOptions.TypeInfoResolverChain.Add(PlumbJsonContext.Default));
			_ = services.AddOptions<JsonOptions>().PostConfigure<DescribedTypes>((o, types) => o.SerializerOptions.TypeInfoResolverChain.Add(types));
		}
		if (selection is { IsExplicit: true })
			options.Selected = selection;
		return new PlumbBuilder(services, options);
	}

	// wraps whatever handles authorization results by now, or the default one; AddAuthorization() only adds where there is none
	private static void AdaptChallenges(IServiceCollection services)
	{
		var previous = services.LastOrDefault(d => d.ServiceType == typeof(IAuthorizationMiddlewareResultHandler) && !d.IsKeyedService);
		if (previous is not null)
			_ = services.Remove(previous);
		services.Add(
			new ServiceDescriptor(
				typeof(IAuthorizationMiddlewareResultHandler),
				provider => new ChallengeResultHandler(Inner(provider, previous)),
				previous?.Lifetime ?? ServiceLifetime.Singleton
			)
		);
	}

	private static IAuthorizationMiddlewareResultHandler Inner(IServiceProvider provider, ServiceDescriptor? previous) => previous switch
	{
		{ ImplementationInstance: IAuthorizationMiddlewareResultHandler instance } => instance,
		{ ImplementationFactory: { } factory } => (IAuthorizationMiddlewareResultHandler)factory(provider),
		{ ImplementationType: { } type } => (IAuthorizationMiddlewareResultHandler)ActivatorUtilities.CreateInstance(provider, type),
		_ => new AuthorizationMiddlewareResultHandler()
	};

	/// <summary>
	/// Answers and reads <c>application/json</c>, with the types of the source-generated <paramref name="context"/>: the entity of each
	/// module, <c>IReadOnlyList</c> of it, and the input of each action have to be in a <c>[JsonSerializable]</c> of it. The build says which
	/// are not (<c>PLMB005</c>), and offers to add them.
	/// </summary>
	public PlumbBuilder AddJson(JsonSerializerContext context)
	{
		ArgumentNullException.ThrowIfNull(context);
		_ = Services.Configure<JsonOptions>(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, context));
		return AddJson();
	}

	/// <summary>
	/// Answers and reads <c>application/json</c>, with whatever resolver the app has set on <c>ConfigureHttpJsonOptions</c>. Prefer
	/// <see cref="AddJson(JsonSerializerContext)"/>, which names the context.
	/// </summary>
	public PlumbBuilder AddJson() => AddRepresentation<JsonRepresentation>();

	public PlumbBuilder AddRepresentation<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRepresentation>() where TRepresentation : class, IRepresentation
	{
		Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRepresentation, TRepresentation>());
		return this;
	}

	/// <summary>
	/// A dry run next to every write that takes a body: <c>POST /notes/_validate</c>, <c>POST /notes/{id}/_validate</c> and
	/// <c>POST /notes/{id}/{action}/_validate</c>. The body is read, checked and answered for as the write would be, and no write is made.
	/// </summary>
	public PlumbBuilder AddValidateRoutes()
	{
		_options.ValidateRoutes = true;
		return this;
	}

	/// <summary>
	/// Runs the jobs of the app's <see cref="Module{TService}"/> modules: schedules at their times and jobs when code starts them, by the built-in engine
	/// over an <see cref="IJobStore"/> (in memory unless the app registers one). An instance that only starts jobs, and leaves running them to another,
	/// says <c>o.Run = false</c>. Jobs are checked when the app starts, and a job that is declared wrongly stops it.
	/// </summary>
	/// <param name="configure">Workers, how often to look for work, leases and retention.</param>
	public PlumbBuilder AddJobs(Action<JobOptions>? configure = null)
	{
		var options = new JobOptions();
		configure?.Invoke(options);
		options.Check();
		if (_options.JobsAdded)
			return this;
		_options.JobsAdded = true;
		Services.TryAddSingleton(options);
		Services.TryAddSingleton<JobStatusPaths>();
		Services.TryAddSingleton(TimeProvider.System);
		Services.TryAddSingleton<InMemoryJobStore>();
		Services.TryAddSingleton<IJobStore>(sp => sp.GetRequiredService<InMemoryJobStore>());
		Services.TryAddSingleton<ILeasingJobStore>(
			sp => sp.GetRequiredService<IJobStore>() as ILeasingJobStore ??
				throw new InvalidOperationException(
					$"{sp.GetRequiredService<IJobStore>().GetType().Name} is the app's IJobStore and does not implement ILeasingJobStore, which the built-in job engine needs to hold a run."
				)
		);
		Services.TryAddSingleton<JobRegistry>();
		Services.TryAddSingleton(
			sp => new InProcessJobEngine(
				sp.GetRequiredService<JobRegistry>(),
				sp.GetRequiredService<ILeasingJobStore>(),
				sp.GetRequiredService<IServiceScopeFactory>(),
				sp.GetRequiredService<JobOptions>(),
				sp.GetRequiredService<TimeProvider>(),
				sp.GetRequiredService<ILoggerFactory>()
			)
		);
		Services.TryAddSingleton<IJobEngine>(sp => sp.GetRequiredService<InProcessJobEngine>());
		Services.TryAddSingleton<IJobs>(
			sp => new JobClient(
				sp.GetRequiredService<JobRegistry>(),
				sp.GetRequiredService<IJobStore>(),
				sp.GetRequiredService<IJobEngine>(),
				sp.GetRequiredService<TimeProvider>(),
				sp.GetRequiredService<JobOptions>()
			)
		);
		Services.AddSingleton<IHostedService>(sp => new JobStartup(sp.GetRequiredService<JobRegistry>(), sp.GetRequiredService<IJobEngine>()));
		if (options.Run)
			Services.AddSingleton<IHostedService>(sp => new JobWorker(sp.GetRequiredService<InProcessJobEngine>()));
		return this;
	}

	/// <summary>
	/// Stops answering a request that matches no route (<c>404</c>) or a method a route does not take (<c>405</c>) with problem details for a
	/// client that accepts them. An app that has its own <c>UseStatusCodePages()</c> or error handling calls this to keep it.
	/// </summary>
	public PlumbBuilder WithoutStatusCodePages()
	{
		_options.StatusPages = false;
		return this;
	}

	/// <summary>Conventions this host adds to one module, on top of what the module declares.</summary>
	public PlumbBuilder Group<TModule>(Action<RouteGroupBuilder> configure)
	{
		_options.Groups.Add((typeof(TModule), configure));
		return this;
	}
}

internal sealed class PlumbOptions
{
	public ModuleList? Selected { get; set; }

	public bool Mapped { get; set; }

	public bool ValidateRoutes { get; set; }

	public bool JobsAdded { get; set; }

	public bool StatusPages { get; set; } = true;

	public bool Formats { get; set; }

	public bool SecurityHeadersOn { get; set; } = true;

	public bool ServerTiming { get; set; }

	public SecurityHeadersOptions SecurityHeaders { get; } = new();

	public List<(Type Module, Action<RouteGroupBuilder> Configure)> Groups { get; } = [];
}
