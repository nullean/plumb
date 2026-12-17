using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>What an engine can do. A job declared with something its engine cannot do stops the app at start, naming the job.</summary>
[Flags]
public enum JobCapabilities
{
	/// <summary>Nothing beyond starting a run.</summary>
	None = 0,

	/// <summary>Starts a schedule at the times of its cron.</summary>
	Cron = 1,

	/// <summary>Starts a run later than now.</summary>
	Delay = 2,

	/// <summary>Tries a failed run again, after a backoff.</summary>
	Retry = 4,

	/// <summary>Stops an attempt that takes too long.</summary>
	Timeout = 8,

	/// <summary>Limits how many runs of one job go at once.</summary>
	Concurrency = 16,

	/// <summary>Skips a time of a schedule whose last run is still going.</summary>
	NoOverlap = 32,

	/// <summary>Stops a run that is already running.</summary>
	Cancel = 64,

	/// <summary>All of the above.</summary>
	All = Cron | Delay | Retry | Timeout | Concurrency | NoOverlap | Cancel
}

/// <summary>
/// When and where the work of jobs happens. <see cref="InProcessJobEngine"/> is the one that comes with the package: workers in the app, over a store.
/// An engine that hands the work to another tool implements this and keeps the run record in the <see cref="IJobStore"/> as the built-in one does, so a
/// status route and an inspector behave the same whichever engine runs the job.
/// </summary>
public interface IJobEngine
{
	/// <summary>What the engine can do.</summary>
	JobCapabilities Capabilities { get; }

	/// <summary>Told once when the app starts what is declared, so that the engine can set up its schedules.</summary>
	ValueTask Register(IReadOnlyList<JobInfo> jobs, CancellationToken cancellation = default);

	/// <summary>A run was recorded: make it happen at <see cref="JobRun.RunAt"/>.</summary>
	ValueTask Started(JobRun run, CancellationToken cancellation = default);

	/// <summary>A run was cancelled: stop it when it is running here.</summary>
	ValueTask Cancelled(JobRunId id, CancellationToken cancellation = default);
}

/// <summary>What the built-in engine and the app's job code are told by <c>AddJobs()</c>.</summary>
public sealed class JobOptions
{
	/// <summary>
	/// Whether this instance runs jobs. False on an instance that only starts them (a web node when a worker node exists), and in a test that drives the
	/// engine itself with <see cref="InProcessJobEngine.RunDue"/>.
	/// </summary>
	public bool Run { get; set; } = true;

	/// <summary>The most runs this instance has going at once, over all jobs.</summary>
	public int Workers { get; set; } = 4;

	/// <summary>How often the engine looks for work that is due, when nothing wakes it sooner.</summary>
	public TimeSpan Poll { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>How long a worker's hold on a run lasts without being renewed. A worker that dies leaves its run to another after this.</summary>
	public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>How long a finished run is kept, or null to keep it for ever.</summary>
	public TimeSpan? Retain { get; set; } = TimeSpan.FromDays(7);

	/// <summary>How often finished runs past <see cref="Retain"/> are removed.</summary>
	public TimeSpan Sweep { get; set; } = TimeSpan.FromMinutes(10);

	internal void Check()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(Workers, 1);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Poll, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Lease, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Sweep, TimeSpan.Zero);
	}
}

/// <summary>
/// The engine that comes with the package: it fires schedules, takes runs from the store and runs them in the app, with retries, timeouts and
/// cancellation, and it holds each run by a lease so that of several instances over one store only one runs it. Trim and AOT clean.
/// </summary>
public sealed class InProcessJobEngine : IJobEngine, IDisposable
{
	private readonly JobRegistry _registry;
	private readonly ILeasingJobStore _store;
	private readonly IServiceScopeFactory _scopes;
	private readonly JobOptions _options;
	private readonly TimeProvider _time;
	private readonly ILogger _log;
	private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..6]}";
	private readonly Lock _gate = new();
	private readonly Dictionary<string, DateTimeOffset> _next = [];
	private readonly Dictionary<string, int> _active = [];
	private readonly ConcurrentDictionary<JobRunId, Control> _controls = new();
	private readonly ConcurrentDictionary<Task, bool> _running = new();
	private readonly SemaphoreSlim _wake = new(0);
	private int _total;
	private bool _initialised;
	private DateTimeOffset _sweptAt;

	internal InProcessJobEngine(
		JobRegistry registry,
		ILeasingJobStore store,
		IServiceScopeFactory scopes,
		JobOptions options,
		TimeProvider time,
		ILoggerFactory logs
	)
	{
		_registry = registry;
		_store = store;
		_scopes = scopes;
		_options = options;
		_time = time;
		_log = logs.CreateLogger("Nullean.Plumb");
	}

	/// <inheritdoc />
	public JobCapabilities Capabilities => JobCapabilities.All;

	/// <inheritdoc />
	public void Dispose() => _wake.Dispose();

	/// <summary>The id this instance holds runs by.</summary>
	public string Instance => _instance;

	/// <inheritdoc />
	public ValueTask Register(IReadOnlyList<JobInfo> jobs, CancellationToken cancellation = default)
	{
		Initialise();
		return ValueTask.CompletedTask;
	}

	/// <inheritdoc />
	public ValueTask Started(JobRun run, CancellationToken cancellation = default)
	{
		if (_wake.CurrentCount == 0)
			_ = _wake.Release();
		return ValueTask.CompletedTask;
	}

	/// <inheritdoc />
	public ValueTask Cancelled(JobRunId id, CancellationToken cancellation = default)
	{
		if (_controls.TryGetValue(id, out var control))
			control.Stop(Why.Cancelled);
		return ValueTask.CompletedTask;
	}

	// the first time each schedule fires is the first one after the app started: a time the app was not running for is not made up
	private void Initialise()
	{
		lock (_gate)
		{
			if (_initialised)
				return;
			_initialised = true;
			var now = _time.GetUtcNow();
			_sweptAt = now;
			foreach (var job in _registry.All.Where(j => j.Spec.Kind == JobKind.Scheduled))
				_next[job.Key] = job.Spec.Cron!.Value.Next(now, job.Spec.Zone) ?? DateTimeOffset.MaxValue;
		}
	}

	/// <summary>
	/// Fires the schedules that are due, then runs every run that may start, and waits for them. What a test drives, with a clock it controls: nothing runs
	/// between calls. Returns how many attempts it made.
	/// </summary>
	public async Task<int> RunDue(CancellationToken cancellation = default)
	{
		Initialise();
		return await Pump(wait: true, cancellation).ConfigureAwait(false);
	}

	/// <summary>The loop of a worker: until <paramref name="stopping"/>, does what is due and waits for more. The hosted service of <c>AddJobs()</c> runs it.</summary>
	public async Task Work(CancellationToken stopping)
	{
		Initialise();
		while (!stopping.IsCancellationRequested)
		{
			try
			{
				_ = await Pump(wait: false, stopping).ConfigureAwait(false);
				await Sweep(stopping).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (stopping.IsCancellationRequested)
			{
				break;
			}
			catch (Exception e)
			{
				Telemetry.EngineFailed(_log, e);
			}
			await Wait(stopping).ConfigureAwait(false);
		}
		// what is running was told to stop and puts its run back for another worker
		await Task.WhenAll(_running.Keys).ConfigureAwait(false);
	}

	private async Task Wait(CancellationToken stopping)
	{
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
		var wake = _wake.WaitAsync(cancel.Token);
		var tick = Task.Delay(_options.Poll, _time, cancel.Token);
		_ = await Task.WhenAny(wake, tick).ConfigureAwait(false);
		await cancel.CancelAsync().ConfigureAwait(false);
		try
		{
			await Task.WhenAll(wake, tick).ConfigureAwait(false);
		}
		catch (OperationCanceledException) { }
	}

	private async Task Sweep(CancellationToken cancellation)
	{
		var now = _time.GetUtcNow();
		if (_options.Retain is not { } keep || now - _sweptAt < _options.Sweep)
			return;
		_sweptAt = now;
		var removed = await _store.Remove(now - keep, cancellation).ConfigureAwait(false);
		if (removed > 0)
			Telemetry.Swept(_log, removed);
	}

	// starts every run that may start; when asked to wait, also waits for them, and for what their ending makes due, so the call returns at rest
	private async Task<int> Pump(bool wait, CancellationToken cancellation)
	{
		await Fire(cancellation).ConfigureAwait(false);
		var attempts = 0;
		var started = new List<Task>();
		while (!cancellation.IsCancellationRequested)
		{
			while (true)
			{
				var eligible = Eligible();
				if (eligible.Count == 0)
					break;
				var run = await _store.TryClaimNext(new JobClaim(eligible, _instance, _time.GetUtcNow(), _options.Lease), cancellation).ConfigureAwait(false);
				if (run is null)
					break;
				attempts++;
				started.Add(Execute(run, cancellation));
			}
			if (!wait || started.Count == 0)
				break;
			await Task.WhenAll(started).ConfigureAwait(false);
			started.Clear();
		}
		return attempts;
	}

	// the jobs that have a free place on this instance
	private List<string> Eligible()
	{
		lock (_gate)
		{
			if (_total >= _options.Workers)
				return [];
			return [.. _registry.All.Where(j => _active.GetValueOrDefault(j.Key) < (j.Spec.Concurrency ?? int.MaxValue)).Select(j => j.Key)];
		}
	}

	// each schedule whose time has come gets one run, for the latest of the times that have: ones missed together are not made up one by one
	private async Task Fire(CancellationToken cancellation)
	{
		var now = _time.GetUtcNow();
		foreach (var job in _registry.All.Where(j => j.Spec.Kind == JobKind.Scheduled))
		{
			DateTimeOffset latest;
			lock (_gate)
			{
				if (!_next.TryGetValue(job.Key, out var due) || due > now)
					continue;
				latest = due;
				var cron = job.Spec.Cron!.Value;
				var following = cron.Next(latest, job.Spec.Zone);
				for (var guard = 0; following is { } at && at <= now; guard++)
				{
					latest = at;
					following = guard < 100_000 ? cron.Next(at, job.Spec.Zone) : cron.Next(now, job.Spec.Zone);
				}
				_next[job.Key] = following ?? DateTimeOffset.MaxValue;
			}
			var run = new JobRun
			{
				Id = JobRunId.New(),
				Module = job.Module,
				Job = job.Name,
				Status = JobStatus.Pending,
				CreatedAt = now,
				ScheduledFor = latest,
				RunAt = latest
			};
			if (!await _store.TryClaimFire(run, job.Spec.AllowOverlap, cancellation).ConfigureAwait(false))
				Telemetry.FireSkipped(_log, job.Module, job.Name);
		}
	}

	private Task Execute(JobRun claimed, CancellationToken stopping)
	{
		var job = _registry.Find(claimed.Module, claimed.Job)!;
		lock (_gate)
		{
			_total++;
			_active[job.Key] = _active.GetValueOrDefault(job.Key) + 1;
		}
		var work = Task.Run(() => Attempt(job, claimed, stopping), CancellationToken.None);
		_ = _running.TryAdd(work, true);
		return work.ContinueWith(
			ended =>
			{
				lock (_gate)
				{
					_total--;
					_active[job.Key]--;
				}
				_ = _running.TryRemove(work, out var _);
			},
			CancellationToken.None,
			TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default
		);
	}

	private enum Why
	{
		None,
		Cancelled,
		LeaseLost
	}

	// what stops one run, and why
	private sealed class Control(CancellationTokenSource work)
	{
		private int _why;

		public Why Reason => (Why)Volatile.Read(ref _why);

		public void Stop(Why why)
		{
			_ = Interlocked.CompareExchange(ref _why, (int)why, 0);
			try
			{
				work.Cancel();
			}
			catch (ObjectDisposedException) { }
		}
	}

	private sealed class Held(JobRun run)
	{
		private readonly Lock _lock = new();
		public JobRun Run { get; private set; } = run;

		public JobRun Change(Func<JobRun, JobRun> change)
		{
			lock (_lock)
				return Run = change(Run);
		}
	}

	private async Task Attempt(JobDefinition job, JobRun claimed, CancellationToken stopping)
	{
		var spec = job.Spec;
		var started = _time.GetTimestamp();
		var held = new Held(claimed);
		if (claimed.Attempt > spec.MaxAttempts)
		{
			// taken from a worker that died, and the attempts it spent were all there were
			_ = await Finish(
				held,
				JobStatus.Failed,
				new JobProblem("The run was lost: the worker that held it stopped and no attempt was left."),
				null
			).ConfigureAwait(false);
			return;
		}
		using var timeout = spec.Timeout is { } limit ? new CancellationTokenSource(limit, _time) : new CancellationTokenSource();
		using var work = CancellationTokenSource.CreateLinkedTokenSource(stopping, timeout.Token);
		var control = new Control(work);
		_controls[claimed.Id] = control;
		using var activity = Telemetry.JobStarted(job.Module, job.Name, claimed.Attempt);
		var outcome = "succeeded";
		var heartbeat = Heartbeats(claimed, control, work.Token);
		try
		{
			using var scope = _scopes.CreateScope();
			var input = _registry.Read(spec.Input, claimed.Input);
			JobContext context = new(claimed.Id, job.Name, claimed.Attempt, claimed.ScheduledFor, work.Token);
			if (spec.Contextualise is { } contextualise)
				context = contextualise(context, status => Report(job, held, status));
			var result = await spec.Body!(scope.ServiceProvider, context, input).ConfigureAwait(false);
			work.Token.ThrowIfCancellationRequested();
			_ = await Finish(held, JobStatus.Succeeded, null, _registry.Write(spec.Output, result)).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (work.IsCancellationRequested)
		{
			if (control.Reason == Why.LeaseLost)
			{
				outcome = "lost";
				Telemetry.Lost(_log, job.Module, job.Name);
			}
			else if (control.Reason == Why.Cancelled)
			{
				outcome = "cancelled";
				_ = await Finish(held, JobStatus.Cancelled, null, null).ConfigureAwait(false);
			}
			else if (timeout.IsCancellationRequested)
			{
				outcome = await Failed(job, held, new JobProblem("The job took too long."), "timeout", null).ConfigureAwait(false);
			}
			else
			{
				// the app is stopping: the run goes back, and the attempt is not counted
				outcome = "released";
				_ = await _store.TryUpdate(
					held.Change(
						r => r with { Status = JobStatus.Pending, Attempt = r.Attempt - 1, RunAt = _time.GetUtcNow(), Instance = null, LeaseUntil = null }
					),
					_instance,
					CancellationToken.None
				).ConfigureAwait(false);
			}
		}
		catch (JobProblemException problem)
		{
			outcome = "failed";
			Telemetry.Failed(_log, job.Module, job.Name, claimed.Attempt, problem);
			_ = await Finish(held, JobStatus.Failed, new JobProblem(problem.Title, problem.Detail, problem.GetType().FullName), null).ConfigureAwait(false);
		}
		catch (Exception e)
		{
			outcome = await Failed(job, held, new JobProblem("The job failed.", null, e.GetType().FullName), "error", e).ConfigureAwait(false);
		}
		finally
		{
			_ = _controls.TryRemove(claimed.Id, out _);
			await work.CancelAsync().ConfigureAwait(false);
			await heartbeat.ConfigureAwait(false);
			Telemetry.JobEnded(activity, job.Module, job.Name, outcome, _time.GetElapsedTime(started));
		}
	}

	// a failed attempt: tried again after the backoff while there are attempts left, else the end
	private async Task<string> Failed(JobDefinition job, Held held, JobProblem problem, string kind, Exception? error)
	{
		var run = held.Run;
		if (run.Attempt < job.Spec.MaxAttempts)
		{
			var wait = job.Spec.Backoff.Delay(run.Attempt);
			Telemetry.Retrying(_log, job.Module, job.Name, run.Attempt, wait, error);
			_ = await _store.TryUpdate(
				held.Change(
					r => r with { Status = JobStatus.Retrying, RunAt = _time.GetUtcNow() + wait, Problem = problem, Instance = null, LeaseUntil = null }
				),
				_instance,
				CancellationToken.None
			).ConfigureAwait(false);
			return "retry";
		}
		Telemetry.GaveUp(_log, job.Module, job.Name, run.Attempt, error);
		_ = await Finish(held, JobStatus.Failed, problem, null).ConfigureAwait(false);
		return kind == "timeout" ? "timeout" : "failed";
	}

	private async Task<bool> Finish(Held held, JobStatus status, JobProblem? problem, string? result)
	{
		var now = _time.GetUtcNow();
		var run = held.Change(
			r => r with { Status = status, FinishedAt = now, Result = result ?? r.Result, Problem = problem, Instance = null, LeaseUntil = null }
		);
		var written = await _store.TryUpdate(run, _instance, CancellationToken.None).ConfigureAwait(false);
		if (!written)
			Telemetry.Lost(_log, run.Module, run.Job);
		return written;
	}

	private async ValueTask Report(JobDefinition job, Held held, object status)
	{
		var run = held.Change(r => r with { Progress = _registry.Write(job.Spec.Status, status) });
		_ = await _store.TryUpdate(run, _instance, CancellationToken.None).ConfigureAwait(false);
	}

	// renews the hold while the attempt goes on, and takes from the store the news that the run was cancelled or taken from this worker
	private async Task Heartbeats(JobRun claimed, Control control, CancellationToken stop)
	{
		using var timer = new PeriodicTimer(_options.Lease / 3, _time);
		try
		{
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
			{
				var held = await _store.Heartbeat(claimed.Id, _instance, _time.GetUtcNow() + _options.Lease, stop).ConfigureAwait(false);
				if (held is null)
				{
					control.Stop(Why.LeaseLost);
					return;
				}
				if (held.CancelRequested)
				{
					control.Stop(Why.Cancelled);
					return;
				}
			}
		}
		catch (OperationCanceledException) { }
	}
}

/// <summary>Runs <see cref="InProcessJobEngine.Work"/> for the life of the host. <c>AddJobs()</c> adds it unless <see cref="JobOptions.Run"/> is false.</summary>
internal sealed class JobWorker(InProcessJobEngine engine) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) => engine.Work(stoppingToken);
}

/// <summary>Checks at start that the jobs are well declared and that the engine can do what they ask, and tells it what is declared.</summary>
internal sealed class JobStartup(JobRegistry registry, IJobEngine engine) : IHostedService
{
	public async Task StartAsync(CancellationToken cancellationToken)
	{
		var missing = new List<string>();
		foreach (var job in registry.All)
		{
			var needs = JobCapabilities.None;
			if (job.Spec.Kind == JobKind.Scheduled)
				needs |= JobCapabilities.Cron;
			if (job.Spec.Kind == JobKind.Scheduled && !job.Spec.AllowOverlap)
				needs |= JobCapabilities.NoOverlap;
			if (job.Spec.MaxAttempts > 1)
				needs |= JobCapabilities.Retry;
			if (job.Spec.Timeout is not null)
				needs |= JobCapabilities.Timeout;
			if (job.Spec.Concurrency is not null)
				needs |= JobCapabilities.Concurrency;
			var lacking = needs & ~engine.Capabilities;
			if (lacking != JobCapabilities.None)
				missing.Add($"{job.Key} needs {lacking}, which {engine.GetType().Name} cannot do.");
		}
		if (missing.Count > 0)
			throw new InvalidOperationException(
				"The jobs declared by this app cannot run on its job engine:" + string.Concat(missing.Select(m => "\n - " + m))
			);
		await engine.Register([.. registry.All.Select(j => j.Info)], cancellationToken).ConfigureAwait(false);
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
