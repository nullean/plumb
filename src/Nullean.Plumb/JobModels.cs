using System.Diagnostics.CodeAnalysis;

namespace Nullean.Plumb;

/// <summary>Where a run of a job is.</summary>
public enum JobStatus
{
	/// <summary>Recorded, and waiting for its time and a free worker.</summary>
	Pending,

	/// <summary>A worker holds it.</summary>
	Running,

	/// <summary>An attempt failed and the next one waits for its backoff.</summary>
	Retrying,

	/// <summary>Done; a <see cref="JobKind.Background"/> job's result is on the run.</summary>
	Succeeded,

	/// <summary>Out of attempts, or failed for good.</summary>
	Failed,

	/// <summary>Cancelled before it finished.</summary>
	Cancelled
}

/// <summary>What a job is for, which decides what a caller can ask of its runs.</summary>
public enum JobKind
{
	/// <summary>Started by the clock (<c>f.Schedule</c>).</summary>
	Scheduled,

	/// <summary>Started by code, and nothing comes back (<c>f.FireAndForget</c>).</summary>
	FireAndForget,

	/// <summary>Started by code, and the caller can ask how it is doing and for its result (<c>f.Background</c>).</summary>
	Background
}

/// <summary>Helpers over <see cref="JobStatus"/>.</summary>
public static class JobStatusExtensions
{
	/// <summary>True for a run that will not change any more: succeeded, failed or cancelled.</summary>
	public static bool IsFinished(this JobStatus status) => status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled;
}

/// <summary>The identity of one run: an opaque string that is safe in a URL and sorts by when it was made.</summary>
public readonly record struct JobRunId(string Value)
{
	/// <summary>A new, unique id.</summary>
	public static JobRunId New() => new(Guid.CreateVersion7().ToString("N"));

	/// <summary>Reads an id as it was written by <see cref="ToString"/>; false for anything that cannot be one.</summary>
	public static bool TryParse([NotNullWhen(true)] string? text, out JobRunId id)
	{
		id = default;
		if (string.IsNullOrEmpty(text) || text.Length > 64 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
			return false;
		id = new JobRunId(text);
		return true;
	}

	/// <inheritdoc />
	public override string ToString() => Value ?? "";
}

/// <summary>
/// Why a run failed, in the shape of an RFC 9457 problem. The title and detail are written to be shown to a caller, so they never carry the message
/// of an exception that was not meant for one: that stays in the log.
/// </summary>
/// <param name="Title">A short, stable sentence.</param>
/// <param name="Detail">More, when the job's own code chose to say it (<see cref="JobProblemException"/>).</param>
/// <param name="ExceptionType">The type of the exception that ended the run, for an operator.</param>
public sealed record JobProblem(string Title, string? Detail = null, string? ExceptionType = null);

/// <summary>
/// One run of a job, as a store keeps it. Everything about a run is here, so an inspector, a status route and a retry all read the same record,
/// whichever engine runs the work.
/// </summary>
public sealed record JobRun
{
	/// <summary>The identity of the run.</summary>
	public required JobRunId Id { get; init; }

	/// <summary>The name of the module that declares the job (its class name).</summary>
	public required string Module { get; init; }

	/// <summary>The name of the job, as the module declared it.</summary>
	public required string Job { get; init; }

	/// <summary>Where the run is.</summary>
	public JobStatus Status { get; init; }

	/// <summary>How many attempts have been started: 0 before the first.</summary>
	public int Attempt { get; init; }

	/// <summary>When the run was recorded.</summary>
	public DateTimeOffset CreatedAt { get; init; }

	/// <summary>The time the run was for: the cron occurrence of a schedule, or the time a caller asked for. With the job, it is what makes a schedule fire once.</summary>
	public DateTimeOffset ScheduledFor { get; init; }

	/// <summary>The earliest time the next attempt may start: <see cref="ScheduledFor"/>, then the end of a backoff.</summary>
	public DateTimeOffset RunAt { get; init; }

	/// <summary>When the first attempt started.</summary>
	public DateTimeOffset? StartedAt { get; init; }

	/// <summary>When the run reached an end.</summary>
	public DateTimeOffset? FinishedAt { get; init; }

	/// <summary>The input, as JSON.</summary>
	public string? Input { get; init; }

	/// <summary>The last progress the job reported, as JSON.</summary>
	public string? Progress { get; init; }

	/// <summary>The result, as JSON.</summary>
	public string? Result { get; init; }

	/// <summary>Why it failed, when it did.</summary>
	public JobProblem? Problem { get; init; }

	/// <summary>Who started it: the id of the user of the request that did, or null.</summary>
	public string? Owner { get; init; }

	/// <summary>The worker that holds the run, while it is running.</summary>
	public string? Instance { get; init; }

	/// <summary>When the worker's hold on the run ends unless it renews it. A run whose lease has passed is taken by another worker.</summary>
	public DateTimeOffset? LeaseUntil { get; init; }

	/// <summary>Someone asked to cancel a run that is already running; its worker stops it at its next heartbeat.</summary>
	public bool CancelRequested { get; init; }
}

/// <summary>Names a schedule or a job without input, as the generated keys of a module do.</summary>
/// <param name="Module">The module that declares it.</param>
/// <param name="Name">Its name.</param>
public readonly record struct JobKey(Type Module, string Name);

/// <summary>Names a job that takes an <typeparamref name="TIn"/> and gives nothing back.</summary>
/// <typeparam name="TIn">The input.</typeparam>
/// <param name="Module">The module that declares it.</param>
/// <param name="Name">Its name.</param>
public readonly record struct JobKey<TIn>(Type Module, string Name);

/// <summary>Names a background job that takes a <typeparamref name="TIn"/> and leaves a <typeparamref name="TOut"/>.</summary>
/// <typeparam name="TIn">The input.</typeparam>
/// <typeparam name="TOut">The result.</typeparam>
/// <param name="Module">The module that declares it.</param>
/// <param name="Name">Its name.</param>
public readonly record struct JobKey<TIn, TOut>(Type Module, string Name);

/// <summary>Names a background job that takes a <typeparamref name="TIn"/>, reports <typeparamref name="TStatus"/> and leaves a <typeparamref name="TOut"/>.</summary>
/// <typeparam name="TIn">The input.</typeparam>
/// <typeparam name="TStatus">What it reports while it runs.</typeparam>
/// <typeparam name="TOut">The result.</typeparam>
/// <param name="Module">The module that declares it.</param>
/// <param name="Name">Its name.</param>
public readonly record struct JobKey<TIn, TStatus, TOut>(Type Module, string Name);

/// <summary>What a job's code is given about its run.</summary>
public class JobContext
{
	internal JobContext(JobRunId id, string job, int attempt, DateTimeOffset scheduledFor, CancellationToken cancel)
	{
		Id = id;
		Job = job;
		Attempt = attempt;
		ScheduledFor = scheduledFor;
		Cancel = cancel;
	}

	/// <summary>The run.</summary>
	public JobRunId Id { get; }

	/// <summary>The job's name.</summary>
	public string Job { get; }

	/// <summary>Which attempt this is, from 1.</summary>
	public int Attempt { get; }

	/// <summary>The time the run was for.</summary>
	public DateTimeOffset ScheduledFor { get; }

	/// <summary>Cancelled when the run is cancelled, when it times out, or when the app is stopping. A job that can take long passes it on.</summary>
	public CancellationToken Cancel { get; }
}

/// <summary>A <see cref="JobContext"/> for a job that reports how far it is.</summary>
/// <typeparam name="TStatus">What is reported.</typeparam>
public sealed class JobContext<TStatus> : JobContext
{
	private readonly Func<object, ValueTask> _report;

	internal JobContext(JobContext inner, Func<object, ValueTask> report) : base(inner.Id, inner.Job, inner.Attempt, inner.ScheduledFor, inner.Cancel) =>
		_report = report;

	/// <summary>Records how far the job is. A caller asking for the run's status sees the last one. Reporting is not free: do it when something worth showing has changed.</summary>
	public ValueTask Report(TStatus status) => _report(status!);
}

/// <summary>How long to wait before the next attempt of a job that failed.</summary>
/// <param name="Initial">The wait after the first attempt.</param>
/// <param name="Factor">What each wait is multiplied by to give the next: 1 for a fixed wait, 2 to double.</param>
/// <param name="Max">No wait is longer than this.</param>
public readonly record struct Backoff(TimeSpan Initial, double Factor, TimeSpan Max)
{
	/// <summary>The same wait every time.</summary>
	public static Backoff Fixed(TimeSpan wait)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.Zero);
		return new Backoff(wait, 1, wait);
	}

	/// <summary>A wait that grows: <paramref name="initial"/>, then times <paramref name="factor"/> each time, up to <paramref name="max"/> (a day when not given).</summary>
	public static Backoff Exponential(TimeSpan initial, double factor = 2, TimeSpan? max = null)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(initial, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
		var cap = max ?? TimeSpan.FromDays(1);
		ArgumentOutOfRangeException.ThrowIfLessThan(cap, initial);
		return new Backoff(initial, factor, cap);
	}

	/// <summary>The wait after attempt number <paramref name="attempt"/> (from 1) has failed.</summary>
	public TimeSpan Delay(int attempt)
	{
		if (attempt < 1 || Initial <= TimeSpan.Zero)
			return TimeSpan.Zero;
		var ticks = Initial.Ticks * Math.Pow(Factor < 1 ? 1 : Factor, attempt - 1);
		var cap = Max < Initial ? Initial : Max;
		return double.IsNaN(ticks) || ticks >= cap.Ticks ? cap : TimeSpan.FromTicks((long)ticks);
	}
}

/// <summary>A job's code throws this to fail the run for good, with something to tell the caller. No attempt follows it.</summary>
/// <param name="title">A short sentence that is safe to show a caller.</param>
/// <param name="detail">More, that is too.</param>
public sealed class JobProblemException(string title, string? detail = null) : Exception(title)
{
	/// <summary>A short sentence that is safe to show a caller.</summary>
	public string Title { get; } = title;

	/// <summary>More, that is safe to show a caller.</summary>
	public string? Detail { get; } = detail;
}

/// <summary>Thrown when the result of a run is asked for and the run did not succeed.</summary>
public sealed class JobFailedException : Exception
{
	internal JobFailedException(JobRunId id, JobStatus status, JobProblem? problem) : base(
			$"Job run {id} {(status == JobStatus.Cancelled ? "was cancelled" : "failed")}{(problem is null ? "." : ": " + problem.Title)}"
		)
	{
		Id = id;
		Status = status;
		Problem = problem;
	}

	/// <summary>The run.</summary>
	public JobRunId Id { get; }

	/// <summary>Failed or cancelled.</summary>
	public JobStatus Status { get; }

	/// <summary>Why, when it is known.</summary>
	public JobProblem? Problem { get; }
}

/// <summary>How a run is, at the moment it was asked.</summary>
/// <param name="Id">The run.</param>
/// <param name="Status">Where it is.</param>
/// <param name="Attempt">The attempt it is on, or the last one made.</param>
/// <param name="StartedAt">When it first started.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="Problem">Why it failed.</param>
public record JobState(JobRunId Id, JobStatus Status, int Attempt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, JobProblem? Problem)
{
	/// <summary>True once it will not change.</summary>
	public bool IsFinished => Status.IsFinished();
}

/// <summary>How a run is, with what the job last reported.</summary>
/// <typeparam name="TStatus">What the job reports.</typeparam>
/// <param name="Id">The run.</param>
/// <param name="Status">Where it is.</param>
/// <param name="Attempt">The attempt it is on, or the last one made.</param>
/// <param name="StartedAt">When it first started.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="Problem">Why it failed.</param>
/// <param name="Progress">The last report, or null before the first.</param>
public sealed record JobState<TStatus>(
	JobRunId Id,
	JobStatus Status,
	int Attempt,
	DateTimeOffset? StartedAt,
	DateTimeOffset? FinishedAt,
	JobProblem? Problem,
	TStatus? Progress
) : JobState(Id, Status, Attempt, StartedAt, FinishedAt, Problem);

/// <summary>What is known of a declared job, for an engine that runs it.</summary>
/// <param name="Module">The module's class name.</param>
/// <param name="Name">The job's name.</param>
/// <param name="Kind">What it is for.</param>
/// <param name="Cron">When it fires, for a schedule.</param>
/// <param name="TimeZone">The zone the cron is in, for a schedule.</param>
/// <param name="AllowOverlap">A schedule may start while its last run is still going.</param>
/// <param name="MaxAttempts">How many attempts a run gets.</param>
/// <param name="Backoff">The wait between them.</param>
/// <param name="Timeout">How long one attempt may take.</param>
/// <param name="Concurrency">How many runs of it may go at once on one instance, or null for no limit but the workers.</param>
public sealed record JobInfo(
	string Module,
	string Name,
	JobKind Kind,
	CronExpression? Cron,
	TimeZoneInfo TimeZone,
	bool AllowOverlap,
	int MaxAttempts,
	Backoff Backoff,
	TimeSpan? Timeout,
	int? Concurrency
);
