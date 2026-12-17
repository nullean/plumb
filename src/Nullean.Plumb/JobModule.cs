using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>What a declared job is, once its module has said it: the same for every engine.</summary>
internal sealed class JobSpec(string name, JobKind kind)
{
	public string Name { get; } = name;
	public JobKind Kind { get; } = kind;
	public CronExpression? Cron { get; set; }
	public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
	public bool AllowOverlap { get; set; }
	public int MaxAttempts { get; set; } = 1;
	public Backoff Backoff { get; set; }
	public TimeSpan? Timeout { get; set; }
	public int? Concurrency { get; set; }
	public Type? Input { get; set; }
	public Type? Status { get; set; }
	public Type? Output { get; set; }

	/// <summary>Runs the code: the service is resolved from the provider, the input is what was stored, the result is what is stored.</summary>
	public Func<IServiceProvider, JobContext, object?, ValueTask<object?>>? Body { get; set; }

	/// <summary>Makes the context of a job that reports, over the plain one.</summary>
	public Func<JobContext, Func<object, ValueTask>, JobContext>? Contextualise { get; set; }
}

/// <summary>The jobs one module declared.</summary>
internal sealed class JobModuleDefinition(Type module, IReadOnlyList<JobSpec> jobs)
{
	public Type Module { get; } = module;
	public IReadOnlyList<JobSpec> Jobs { get; } = jobs;
}

/// <summary>The part of a module that does not depend on its service: what the framework needs to find it and read what it declares.</summary>
public abstract class ServiceModule
{
	internal ServiceModule()
	{ }

	internal abstract Type ServiceType { get; }

	internal abstract JobModuleDefinition Describe();
}

/// <summary>
/// What the generated <c>AddModules()</c> registers for each <see cref="Module{TService}"/> it finds. It is not something to write by hand.
/// </summary>
/// <param name="module">The module.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServiceModuleRegistration(ServiceModule module)
{
	internal ServiceModule Module { get; } = module;
}

/// <summary>
/// A slice with no record of its own: it declares what it does through a <see cref="ModuleBuilder{TService}"/>, and the service it names answers it.
/// What it declares decides what it is: today jobs (<c>Schedule</c>, <c>FireAndForget</c>, <c>Background</c>), which run without a request and
/// have no routes. Beside it, <see cref="Module{T, TId, TService}"/> is the slice over a record, with its routes.
/// </summary>
/// <typeparam name="TService">The service the module's code calls. It is registered by <c>AddModules()</c> as for any module.</typeparam>
public abstract class Module<TService> : ServiceModule where TService : class
{
	/// <summary>
	/// The route the module lives under, for what it declares that has one. <c>[Module("/reports")]</c> on the class sets it, and so does overriding this.
	/// The default is the class name without a trailing <c>Module</c>, in lower case with dashes: <c>NoteJobs</c> is <c>/note-jobs</c>.
	/// </summary>
	protected internal virtual string Pattern =>
		(Attribute.GetCustomAttribute(GetType(), typeof(ModuleAttribute)) as ModuleAttribute)?.Pattern ??
			("/" + ModuleNames.Kebab(Telemetry.ModuleClassName(GetType())));

	/// <summary>Says what the module declares. It is called once, when the app starts.</summary>
	protected abstract void Configure(ModuleBuilder<TService> f);

	internal override Type ServiceType => typeof(TService);

	internal override JobModuleDefinition Describe()
	{
		var builder = new ModuleBuilder<TService>();
		Configure(builder);
		return new JobModuleDefinition(GetType(), builder.Jobs);
	}
}

/// <summary>
/// What a <see cref="Module{TService}"/> declares. Each method names what the caller of the job gets back, so the choices are in front of you:
/// <list type="bullet">
/// <item><see cref="Schedule(string, CronExpression)"/>: the clock starts it.</item>
/// <item><see cref="FireAndForget(string)"/>: code starts it and nothing comes back.</item>
/// <item><see cref="Background{TIn, TOut}(string)"/>: code starts it, and can ask how it is doing and for what it made.</item>
/// </list>
/// The name is a string literal of lower-case words and dashes: the generator reads it to write the typed key that starts the job.
/// </summary>
/// <typeparam name="TService">The service the code of the jobs calls.</typeparam>
public sealed class ModuleBuilder<TService> where TService : class
{
	internal ModuleBuilder()
	{ }

	internal List<JobSpec> Jobs { get; } = [];

	private T Add<T>(JobSpec spec, Func<JobSpec, T> declaration)
	{
		Jobs.Add(spec);
		return declaration(spec);
	}

	/// <summary>Work the clock starts, at the times <paramref name="when"/> says. A time missed while the app was not running is not made up for.</summary>
	public ScheduledJob<TService> Schedule(string name, CronExpression when)
	{
		var spec = new JobSpec(name, JobKind.Scheduled) { Cron = when };
		return Add(spec, s => new ScheduledJob<TService>(s));
	}

	/// <summary>Work the clock starts, as cron text. The text is checked when the project builds when it is a literal, and when the app starts when it is not.</summary>
	public ScheduledJob<TService> Schedule(string name, string cron) => Schedule(name, CronExpression.Parse(cron));

	/// <summary>Work that code starts, with no input, and nothing comes back.</summary>
	public FireAndForgetJob<TService> FireAndForget(string name) => Add(new JobSpec(name, JobKind.FireAndForget), s => new FireAndForgetJob<TService>(s));

	/// <summary>Work that code starts with an input, and nothing comes back.</summary>
	/// <typeparam name="TIn">The input, a record that is in the app's <c>JsonSerializerContext</c>.</typeparam>
	public FireAndForgetJob<TService, TIn> FireAndForget<TIn>(string name) =>
		Add(new JobSpec(name, JobKind.FireAndForget) { Input = typeof(TIn) }, s => new FireAndForgetJob<TService, TIn>(s));

	/// <summary>Work that code starts with an input, and that the caller can follow: start, then status, then result.</summary>
	/// <typeparam name="TIn">The input.</typeparam>
	/// <typeparam name="TOut">What the job makes.</typeparam>
	public BackgroundJob<TService, TIn, TOut> Background<TIn, TOut>(string name) =>
		Add(new JobSpec(name, JobKind.Background) { Input = typeof(TIn), Output = typeof(TOut) }, s => new BackgroundJob<TService, TIn, TOut>(s));

	/// <summary>Work that code starts with an input, that reports how far it is, and that the caller can follow: start, then status with progress, then result.</summary>
	/// <typeparam name="TIn">The input.</typeparam>
	/// <typeparam name="TStatus">What the job reports while it runs.</typeparam>
	/// <typeparam name="TOut">What the job makes.</typeparam>
	public BackgroundJob<TService, TIn, TStatus, TOut> Background<TIn, TStatus, TOut>(string name) =>
		Add(new JobSpec(name, JobKind.Background) { Input = typeof(TIn), Status = typeof(TStatus), Output = typeof(TOut) }, s =>
		{
			s.Contextualise = static (context, report) => new JobContext<TStatus>(context, report);
			return new BackgroundJob<TService, TIn, TStatus, TOut>(s);
		});
}

/// <summary>What every job can be told: how often to try, and for how long.</summary>
/// <typeparam name="TSelf">The declaration itself, so the calls chain.</typeparam>
/// <typeparam name="TService">The service the code calls.</typeparam>
public abstract class JobDeclaration<TSelf, TService> where TSelf : JobDeclaration<TSelf, TService> where TService : class
{
	internal JobDeclaration(JobSpec spec) => Spec = spec;

	internal JobSpec Spec { get; }

	/// <summary>
	/// Tries again when the code throws, up to <paramref name="attempts"/> times in all, waiting by <paramref name="backoff"/> between them (no wait when
	/// not given). A <see cref="JobProblemException"/> is not tried again. By default a job gets one attempt.
	/// </summary>
	public TSelf Retry(int attempts, Backoff backoff = default)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
		Spec.MaxAttempts = attempts;
		Spec.Backoff = backoff;
		return (TSelf)this;
	}

	/// <summary>Cancels an attempt that takes longer than <paramref name="limit"/>: its <see cref="JobContext.Cancel"/> is cancelled, and it counts as a failed attempt.</summary>
	public TSelf Timeout(TimeSpan limit)
	{
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
		Spec.Timeout = limit;
		return (TSelf)this;
	}

	internal TSelf Bind(Func<TService, JobContext, object?, ValueTask<object?>> body)
	{
		if (Spec.Body is not null)
			throw new InvalidOperationException($"The job '{Spec.Name}' is given a body twice.");
		Spec.Body = (services, context, input) => body(services.GetRequiredService<TService>(), context, input);
		return (TSelf)this;
	}
}

/// <summary>A job that code starts: how many of it run at once on one instance.</summary>
/// <typeparam name="TSelf">The declaration itself, so the calls chain.</typeparam>
/// <typeparam name="TService">The service the code calls.</typeparam>
public abstract class OnDemandJob<TSelf, TService> : JobDeclaration<TSelf, TService> where TSelf : OnDemandJob<TSelf, TService> where TService : class
{
	internal OnDemandJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>At most <paramref name="max"/> runs of this job at once on one instance. Without it, only the app's worker count limits it.</summary>
	public TSelf Concurrency(int max)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
		Spec.Concurrency = max;
		return (TSelf)this;
	}
}

/// <summary>A job the clock starts.</summary>
/// <typeparam name="TService">The service the code calls.</typeparam>
public sealed class ScheduledJob<TService> : JobDeclaration<ScheduledJob<TService>, TService> where TService : class
{
	internal ScheduledJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>The zone the schedule's times are in, by its id (<c>"Europe/Amsterdam"</c>). UTC when not said.</summary>
	public ScheduledJob<TService> TimeZone(string id) => TimeZone(TimeZoneInfo.FindSystemTimeZoneById(id));

	/// <summary>The zone the schedule's times are in. UTC when not said.</summary>
	public ScheduledJob<TService> TimeZone(TimeZoneInfo zone)
	{
		ArgumentNullException.ThrowIfNull(zone);
		Spec.Zone = zone;
		return this;
	}

	/// <summary>Starts at each time even when the last run is still going. By default a time that finds the last run unfinished is skipped.</summary>
	public ScheduledJob<TService> AllowOverlap()
	{
		Spec.AllowOverlap = true;
		return this;
	}

	/// <summary>The code, which runs to the end.</summary>
	public ScheduledJob<TService> Use(Action<TService> call) =>
		Bind((service, _, _) =>
		{
			call(service);
			return default;
		});

	/// <inheritdoc cref="Use(Action{TService})"/>
	public ScheduledJob<TService> Use(Action<TService, JobContext> call) =>
		Bind((service, context, _) =>
		{
			call(service, context);
			return default;
		});

	/// <summary>The code, awaited.</summary>
	public ScheduledJob<TService> UseAsync(Func<TService, Task> call) =>
		Bind(async (service, _, _) =>
		{
			await call(service).ConfigureAwait(false);
			return null;
		});

	/// <inheritdoc cref="UseAsync(Func{TService, Task})"/>
	public ScheduledJob<TService> UseAsync(Func<TService, JobContext, Task> call) =>
		Bind(async (service, context, _) =>
		{
			await call(service, context).ConfigureAwait(false);
			return null;
		});
}

/// <summary>A job code starts, with no input, that gives nothing back.</summary>
/// <typeparam name="TService">The service the code calls.</typeparam>
public sealed class FireAndForgetJob<TService> : OnDemandJob<FireAndForgetJob<TService>, TService> where TService : class
{
	internal FireAndForgetJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>The code, which runs to the end.</summary>
	public FireAndForgetJob<TService> Use(Action<TService, JobContext> call) =>
		Bind((service, context, _) =>
		{
			call(service, context);
			return default;
		});

	/// <summary>The code, awaited.</summary>
	public FireAndForgetJob<TService> UseAsync(Func<TService, JobContext, Task> call) =>
		Bind(async (service, context, _) =>
		{
			await call(service, context).ConfigureAwait(false);
			return null;
		});
}

/// <summary>A job code starts, with an input, that gives nothing back.</summary>
/// <typeparam name="TService">The service the code calls.</typeparam>
/// <typeparam name="TIn">The input.</typeparam>
public sealed class FireAndForgetJob<TService, TIn> : OnDemandJob<FireAndForgetJob<TService, TIn>, TService> where TService : class
{
	internal FireAndForgetJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>The code, which runs to the end.</summary>
	public FireAndForgetJob<TService, TIn> Use(Action<TService, TIn, JobContext> call) =>
		Bind((service, context, input) =>
		{
			call(service, (TIn)input!, context);
			return default;
		});

	/// <summary>The code, awaited.</summary>
	public FireAndForgetJob<TService, TIn> UseAsync(Func<TService, TIn, JobContext, Task> call) =>
		Bind(async (service, context, input) =>
		{
			await call(service, (TIn)input!, context).ConfigureAwait(false);
			return null;
		});
}

/// <summary>A job code starts with an input, and the caller follows: status, then result.</summary>
/// <typeparam name="TService">The service the code calls.</typeparam>
/// <typeparam name="TIn">The input.</typeparam>
/// <typeparam name="TOut">What the job makes.</typeparam>
public sealed class BackgroundJob<TService, TIn, TOut> : OnDemandJob<BackgroundJob<TService, TIn, TOut>, TService> where TService : class
{
	internal BackgroundJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>The code, which runs to the end and gives the result.</summary>
	public BackgroundJob<TService, TIn, TOut> Use(Func<TService, TIn, JobContext, TOut> call) =>
		Bind((service, context, input) => ValueTask.FromResult<object?>(call(service, (TIn)input!, context)));

	/// <summary>The code, awaited, giving the result.</summary>
	public BackgroundJob<TService, TIn, TOut> UseAsync(Func<TService, TIn, JobContext, Task<TOut>> call) =>
		Bind(async (service, context, input) => await call(service, (TIn)input!, context).ConfigureAwait(false));
}

/// <summary>A job code starts with an input, that reports how far it is, and the caller follows: status with progress, then result.</summary>
/// <typeparam name="TService">The service the code calls.</typeparam>
/// <typeparam name="TIn">The input.</typeparam>
/// <typeparam name="TStatus">What the job reports.</typeparam>
/// <typeparam name="TOut">What the job makes.</typeparam>
public sealed class BackgroundJob<TService, TIn, TStatus, TOut> : OnDemandJob<BackgroundJob<TService, TIn, TStatus, TOut>, TService> where TService : class
{
	internal BackgroundJob(JobSpec spec) : base(spec)
	{ }

	/// <summary>The code, which runs to the end and gives the result.</summary>
	public BackgroundJob<TService, TIn, TStatus, TOut> Use(Func<TService, TIn, JobContext<TStatus>, TOut> call) =>
		Bind((service, context, input) => ValueTask.FromResult<object?>(call(service, (TIn)input!, (JobContext<TStatus>)context)));

	/// <summary>The code, awaited, giving the result.</summary>
	public BackgroundJob<TService, TIn, TStatus, TOut> UseAsync(Func<TService, TIn, JobContext<TStatus>, Task<TOut>> call) =>
		Bind(async (service, context, input) => await call(service, (TIn)input!, (JobContext<TStatus>)context).ConfigureAwait(false));
}
