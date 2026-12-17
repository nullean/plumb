namespace Nullean.Plumb;

/// <summary>What <see cref="IJobStore.List"/> is asked: every filter given must match.</summary>
/// <param name="Module">Only this module's jobs.</param>
/// <param name="Job">Only this job (needs <paramref name="Module"/>).</param>
/// <param name="Status">Only runs in this status.</param>
/// <param name="Owner">Only runs this user started.</param>
/// <param name="Limit">The most runs to return, newest first.</param>
/// <param name="Cursor">The <see cref="JobPage.Next"/> of the page before.</param>
public sealed record JobQuery(string? Module = null, string? Job = null, JobStatus? Status = null, string? Owner = null, int Limit = 50, string? Cursor = null);

/// <summary>A page of runs, newest first.</summary>
/// <param name="Items">The runs.</param>
/// <param name="Next">Ask for the next page with this cursor; null when this was the last.</param>
public sealed record JobPage(IReadOnlyList<JobRun> Items, string? Next);

/// <summary>What a worker asks <see cref="ILeasingJobStore.TryClaimNext"/> for.</summary>
/// <param name="Jobs">The jobs it can take a run of now, as <c>Module/Job</c>: a job that is at its concurrency, or that this deployment does not know, is left out.</param>
/// <param name="Instance">Who is asking.</param>
/// <param name="Now">The time, as the worker has it.</param>
/// <param name="Lease">How long the hold lasts without a heartbeat.</param>
public sealed record JobClaim(IReadOnlyCollection<string> Jobs, string Instance, DateTimeOffset Now, TimeSpan Lease);

/// <summary>
/// Where the runs of jobs are kept: the one record that every engine, status route and inspector reads. A store is the place to put a database
/// behind jobs; <see cref="InMemoryJobStore"/> is the default, and right for one instance and for tests. An implementation is checked by the same
/// contract tests the in-memory one is.
/// </summary>
public interface IJobStore
{
	/// <summary>Records a new run. A run with the same id is a mistake and throws.</summary>
	ValueTask Create(JobRun run, CancellationToken cancellation = default);

	/// <summary>The run, or null when there is none (it never was, or retention removed it).</summary>
	ValueTask<JobRun?> Get(JobRunId id, CancellationToken cancellation = default);

	/// <summary>Replaces a run as it is. False when there is none.</summary>
	ValueTask<bool> Update(JobRun run, CancellationToken cancellation = default);

	/// <summary>
	/// Cancels a run that has not started, or marks a running one to be stopped by its worker. False when there is none or it already ended.
	/// </summary>
	ValueTask<bool> TryCancel(JobRunId id, DateTimeOffset at, CancellationToken cancellation = default);

	/// <summary>Runs, newest first.</summary>
	ValueTask<JobPage> List(JobQuery query, CancellationToken cancellation = default);

	/// <summary>Removes the runs that ended before <paramref name="finishedBefore"/>, and says how many.</summary>
	ValueTask<int> Remove(DateTimeOffset finishedBefore, CancellationToken cancellation = default);
}

/// <summary>
/// What the built-in engine needs of a store besides the record: to make sure that of several instances only one fires a schedule and only one takes a
/// run. A store over a database implements these with a unique key and an atomic update.
/// </summary>
public interface ILeasingJobStore : IJobStore
{
	/// <summary>
	/// Records a run of a schedule for one of its times, unless one was already recorded for that time (by this or another instance) or, when
	/// <paramref name="allowOverlap"/> is false, an earlier run of the job has not ended. True when this call recorded it.
	/// </summary>
	ValueTask<bool> TryClaimFire(JobRun run, bool allowOverlap, CancellationToken cancellation = default);

	/// <summary>
	/// Takes the next run that may start now: pending or retrying with its time come, or running with a lease that has run out (its worker is gone).
	/// The run comes back as running, its attempt counted, held by the caller until the lease ends. Null when nothing can start.
	/// </summary>
	ValueTask<JobRun?> TryClaimNext(JobClaim claim, CancellationToken cancellation = default);

	/// <summary>
	/// Extends the hold of <paramref name="instance"/> on a run. Returns the run, or null when the hold is lost (the run ended, or another worker took it
	/// after the lease ran out): the caller stops and writes nothing more.
	/// </summary>
	ValueTask<JobRun?> Heartbeat(JobRunId id, string instance, DateTimeOffset leaseUntil, CancellationToken cancellation = default);

	/// <summary>Replaces a run, if <paramref name="instance"/> still holds it. False when it does not: the work is no longer this worker's to record.</summary>
	ValueTask<bool> TryUpdate(JobRun run, string instance, CancellationToken cancellation = default);
}

/// <summary>
/// Runs in memory: correct for one instance and for tests, gone with the process. Safe to use from many threads.
/// </summary>
public sealed class InMemoryJobStore : ILeasingJobStore
{
	private readonly Lock _lock = new();
	private readonly Dictionary<JobRunId, JobRun> _runs = [];
	private readonly HashSet<(string Module, string Job, DateTimeOffset At)> _fires = [];

	/// <inheritdoc />
	public ValueTask Create(JobRun run, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(run);
		lock (_lock)
		{
			if (!_runs.TryAdd(run.Id, run))
				throw new InvalidOperationException($"A run {run.Id} exists already.");
		}
		return ValueTask.CompletedTask;
	}

	/// <inheritdoc />
	public ValueTask<JobRun?> Get(JobRunId id, CancellationToken cancellation = default)
	{
		lock (_lock)
			return ValueTask.FromResult(_runs.GetValueOrDefault(id));
	}

	/// <inheritdoc />
	public ValueTask<bool> Update(JobRun run, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(run);
		lock (_lock)
		{
			if (!_runs.ContainsKey(run.Id))
				return ValueTask.FromResult(false);
			_runs[run.Id] = run;
			return ValueTask.FromResult(true);
		}
	}

	/// <inheritdoc />
	public ValueTask<bool> TryCancel(JobRunId id, DateTimeOffset at, CancellationToken cancellation = default)
	{
		lock (_lock)
		{
			if (!_runs.TryGetValue(id, out var run) || run.Status.IsFinished())
				return ValueTask.FromResult(false);
			_runs[id] = run.Status == JobStatus.Running
				? run with { CancelRequested = true }
				: run with { Status = JobStatus.Cancelled, FinishedAt = at, Instance = null, LeaseUntil = null };
			return ValueTask.FromResult(true);
		}
	}

	/// <inheritdoc />
	public ValueTask<JobPage> List(JobQuery query, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(query);
		var limit = Math.Clamp(query.Limit, 1, 500);
		(DateTimeOffset At, string Id)? after = null;
		if (query.Cursor is not null)
		{
			var parts = query.Cursor.Split(':', 2);
			if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks))
				throw new ArgumentException("That is not a cursor this store gave.", nameof(query));
			after = (new DateTimeOffset(ticks, TimeSpan.Zero), parts[1]);
		}
		lock (_lock)
		{
			var matching = _runs
				.Values
				.Where(
					r => (query.Module is null || r.Module == query.Module) && (query.Job is null || r.Job == query.Job) &&
						(query.Status is null || r.Status == query.Status) && (query.Owner is null || r.Owner == query.Owner)
				)
				.OrderByDescending(r => r.CreatedAt)
				.ThenByDescending(r => r.Id.Value, StringComparer.Ordinal)
				.Where(r => after is not { } a || r.CreatedAt < a.At || (r.CreatedAt == a.At && string.CompareOrdinal(r.Id.Value, a.Id) < 0))
				.Take(limit + 1)
				.ToList();
			var more = matching.Count > limit;
			var items = matching.Take(limit).ToList();
			var next = more ? $"{items[^1].CreatedAt.UtcTicks}:{items[^1].Id.Value}" : null;
			return ValueTask.FromResult(new JobPage(items, next));
		}
	}

	/// <inheritdoc />
	public ValueTask<int> Remove(DateTimeOffset finishedBefore, CancellationToken cancellation = default)
	{
		lock (_lock)
		{
			var gone = _runs.Values.Where(r => r.FinishedAt is { } at && at < finishedBefore).Select(r => r.Id).ToList();
			foreach (var id in gone)
				_ = _runs.Remove(id);
			// the record that a time fired goes with the runs of it: a schedule only fires for times after the oldest one kept
			_ = _fires.RemoveWhere(f => f.At < finishedBefore && !_runs.Values.Any(r => r.Module == f.Module && r.Job == f.Job && r.ScheduledFor == f.At));
			return ValueTask.FromResult(gone.Count);
		}
	}

	/// <inheritdoc />
	public ValueTask<bool> TryClaimFire(JobRun run, bool allowOverlap, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(run);
		lock (_lock)
		{
			if (_fires.Contains((run.Module, run.Job, run.ScheduledFor)))
				return ValueTask.FromResult(false);
			if (!allowOverlap && _runs.Values.Any(r => r.Module == run.Module && r.Job == run.Job && !r.Status.IsFinished()))
			{
				// this time is skipped for good, not tried again on the next pass
				_ = _fires.Add((run.Module, run.Job, run.ScheduledFor));
				return ValueTask.FromResult(false);
			}
			_ = _fires.Add((run.Module, run.Job, run.ScheduledFor));
			_runs.Add(run.Id, run);
			return ValueTask.FromResult(true);
		}
	}

	/// <inheritdoc />
	public ValueTask<JobRun?> TryClaimNext(JobClaim claim, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(claim);
		lock (_lock)
		{
			var next = _runs
				.Values
				.Where(r => claim.Jobs.Contains(r.Module + "/" + r.Job) && Claimable(r, claim.Now))
				.OrderBy(r => r.RunAt)
				.ThenBy(r => r.CreatedAt)
				.ThenBy(r => r.Id.Value, StringComparer.Ordinal)
				.FirstOrDefault();
			if (next is null)
				return ValueTask.FromResult<JobRun?>(null);
			var taken = next with
			{
				Status = JobStatus.Running,
				Attempt = next.Attempt + 1,
				StartedAt = next.StartedAt ?? claim.Now,
				Instance = claim.Instance,
				LeaseUntil = claim.Now + claim.Lease
			};
			_runs[taken.Id] = taken;
			return ValueTask.FromResult<JobRun?>(taken);
		}
	}

	private static bool Claimable(JobRun run, DateTimeOffset now) => run.Status switch
	{
		JobStatus.Pending or JobStatus.Retrying => run.RunAt <= now,
		JobStatus.Running => run.LeaseUntil is { } until && until < now,
		_ => false
	};

	/// <inheritdoc />
	public ValueTask<JobRun?> Heartbeat(JobRunId id, string instance, DateTimeOffset leaseUntil, CancellationToken cancellation = default)
	{
		lock (_lock)
		{
			if (!_runs.TryGetValue(id, out var run) || run.Status != JobStatus.Running || run.Instance != instance)
				return ValueTask.FromResult<JobRun?>(null);
			var renewed = run with { LeaseUntil = leaseUntil };
			_runs[id] = renewed;
			return ValueTask.FromResult<JobRun?>(renewed);
		}
	}

	/// <inheritdoc />
	public ValueTask<bool> TryUpdate(JobRun run, string instance, CancellationToken cancellation = default)
	{
		ArgumentNullException.ThrowIfNull(run);
		lock (_lock)
		{
			if (!_runs.TryGetValue(run.Id, out var held) || held.Status != JobStatus.Running || held.Instance != instance)
				return ValueTask.FromResult(false);
			// a request to cancel that came in since is not lost by a worker writing its progress
			_runs[run.Id] = run with { CancelRequested = held.CancelRequested || run.CancelRequested };
			return ValueTask.FromResult(true);
		}
	}
}
