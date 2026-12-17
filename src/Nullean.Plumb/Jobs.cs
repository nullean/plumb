namespace Nullean.Plumb;

/// <summary>
/// Starts jobs and follows their runs. A job is named by the typed key the generator writes for its module (<c>NoteJobsKeys.Export</c>), so the input
/// is checked where it is given and what comes back has the job's own types. Inject it into a service or an action.
/// </summary>
public interface IJobs
{
	/// <summary>Starts a <see cref="ModuleBuilder{TService}.FireAndForget(string)"/> job, or a schedule outside its times.</summary>
	/// <param name="key">The job.</param>
	/// <param name="after">Not before this long from now.</param>
	/// <param name="owner">Who is starting it, for who may read it later: the id of the user of the request, when there is one.</param>
	/// <param name="cancellation">Cancels the recording, not the run.</param>
	Task<JobHandle> Start(JobKey key, TimeSpan? after = null, string? owner = null, CancellationToken cancellation = default);

	/// <summary>Starts a <see cref="ModuleBuilder{TService}.FireAndForget{TIn}(string)"/> job.</summary>
	/// <typeparam name="TIn">The input.</typeparam>
	/// <param name="key">The job.</param>
	/// <param name="input">What the job is given.</param>
	/// <param name="after">Not before this long from now.</param>
	/// <param name="owner">Who is starting it, for who may read it later: the id of the user of the request, when there is one.</param>
	/// <param name="cancellation">Cancels the recording, not the run.</param>
	Task<JobHandle> Start<TIn>(JobKey<TIn> key, TIn input, TimeSpan? after = null, string? owner = null, CancellationToken cancellation = default);

	/// <summary>Starts a <see cref="ModuleBuilder{TService}.Background{TIn, TOut}(string)"/> job.</summary>
	/// <typeparam name="TIn">The input.</typeparam>
	/// <typeparam name="TOut">What the job makes.</typeparam>
	/// <param name="key">The job.</param>
	/// <param name="input">What the job is given.</param>
	/// <param name="after">Not before this long from now.</param>
	/// <param name="owner">Who is starting it, for who may read it later: the id of the user of the request, when there is one.</param>
	/// <param name="cancellation">Cancels the recording, not the run.</param>
	Task<JobHandle<TOut>> Start<TIn, TOut>(
		JobKey<TIn, TOut> key,
		TIn input,
		TimeSpan? after = null,
		string? owner = null,
		CancellationToken cancellation = default
	);

	/// <summary>Starts a <see cref="ModuleBuilder{TService}.Background{TIn, TStatus, TOut}(string)"/> job.</summary>
	/// <typeparam name="TIn">The input.</typeparam>
	/// <typeparam name="TStatus">What the job reports.</typeparam>
	/// <typeparam name="TOut">What the job makes.</typeparam>
	/// <param name="key">The job.</param>
	/// <param name="input">What the job is given.</param>
	/// <param name="after">Not before this long from now.</param>
	/// <param name="owner">Who is starting it, for who may read it later: the id of the user of the request, when there is one.</param>
	/// <param name="cancellation">Cancels the recording, not the run.</param>
	Task<JobHandle<TStatus, TOut>> Start<TIn, TStatus, TOut>(
		JobKey<TIn, TStatus, TOut> key,
		TIn input,
		TimeSpan? after = null,
		string? owner = null,
		CancellationToken cancellation = default
	);

	/// <summary>The handle of a run that was started before, from the id kept of it. No call is made until the handle is asked something.</summary>
	/// <param name="key">The job.</param>
	/// <param name="id">The run.</param>
	JobHandle Get(JobKey key, JobRunId id);

	/// <inheritdoc cref="Get(JobKey, JobRunId)"/>
	JobHandle Get<TIn>(JobKey<TIn> key, JobRunId id);

	/// <inheritdoc cref="Get(JobKey, JobRunId)"/>
	JobHandle<TOut> Get<TIn, TOut>(JobKey<TIn, TOut> key, JobRunId id);

	/// <inheritdoc cref="Get(JobKey, JobRunId)"/>
	JobHandle<TStatus, TOut> Get<TIn, TStatus, TOut>(JobKey<TIn, TStatus, TOut> key, JobRunId id);

	/// <summary>The record of a run, whatever job it is of: what an inspector or a status route reads. Null when there is none.</summary>
	Task<JobRun?> Find(JobRunId id, CancellationToken cancellation = default);

	/// <summary>Runs, newest first.</summary>
	Task<JobPage> List(JobQuery query, CancellationToken cancellation = default);

	/// <summary>
	/// Cancels a run: one that has not started never will, and one that is running has its <see cref="JobContext.Cancel"/> cancelled by its worker. False when
	/// there is no such run or it already ended.
	/// </summary>
	Task<bool> Cancel(JobRunId id, CancellationToken cancellation = default);
}

/// <summary>A run of a job that gives nothing back.</summary>
public sealed class JobHandle
{
	private readonly JobClient _client;

	internal JobHandle(JobClient client, JobRunId id)
	{
		_client = client;
		Id = id;
	}

	/// <summary>The run: keep it to ask after it later.</summary>
	public JobRunId Id { get; }

	/// <summary>How the run is now.</summary>
	public async Task<JobState> Status(CancellationToken cancellation = default) =>
		JobClient.State(await _client.Require(Id, cancellation).ConfigureAwait(false));

	/// <summary>Waits until the run ends, and throws <see cref="JobFailedException"/> when it did not succeed.</summary>
	public async Task Wait(CancellationToken cancellation = default) => _ = await _client.Await(Id, cancellation).ConfigureAwait(false);

	/// <inheritdoc cref="IJobs.Cancel"/>
	public Task<bool> Cancel(CancellationToken cancellation = default) => _client.Cancel(Id, cancellation);
}

/// <summary>A run of a background job: how it is, and what it made.</summary>
/// <typeparam name="TOut">What the job makes.</typeparam>
public sealed class JobHandle<TOut>
{
	private readonly JobClient _client;
	private readonly JobRegistry _registry;
	private readonly JobDefinition _job;

	internal JobHandle(JobClient client, JobRegistry registry, JobDefinition job, JobRunId id)
	{
		_client = client;
		_registry = registry;
		_job = job;
		Id = id;
	}

	/// <summary>The run: keep it to ask after it later.</summary>
	public JobRunId Id { get; }

	/// <summary>How the run is now.</summary>
	public async Task<JobState> Status(CancellationToken cancellation = default) =>
		JobClient.State(await _client.Require(Id, cancellation).ConfigureAwait(false));

	/// <summary>Waits until the run ends and gives what it made. Throws <see cref="JobFailedException"/> when it did not succeed.</summary>
	public async Task<TOut> Result(CancellationToken cancellation = default) =>
		(TOut)_registry.Read(_job.Spec.Output, (await _client.Await(Id, cancellation).ConfigureAwait(false)).Result)!;

	/// <inheritdoc cref="IJobs.Cancel"/>
	public Task<bool> Cancel(CancellationToken cancellation = default) => _client.Cancel(Id, cancellation);
}

/// <summary>A run of a background job that reports: how it is with what it last said, and what it made.</summary>
/// <typeparam name="TStatus">What the job reports.</typeparam>
/// <typeparam name="TOut">What the job makes.</typeparam>
public sealed class JobHandle<TStatus, TOut>
{
	private readonly JobClient _client;
	private readonly JobRegistry _registry;
	private readonly JobDefinition _job;

	internal JobHandle(JobClient client, JobRegistry registry, JobDefinition job, JobRunId id)
	{
		_client = client;
		_registry = registry;
		_job = job;
		Id = id;
	}

	/// <summary>The run: keep it to ask after it later.</summary>
	public JobRunId Id { get; }

	/// <summary>How the run is now, with the last thing it reported.</summary>
	public async Task<JobState<TStatus>> Status(CancellationToken cancellation = default)
	{
		var run = await _client.Require(Id, cancellation).ConfigureAwait(false);
		var state = JobClient.State(run);
		return new JobState<TStatus>(
			state.Id,
			state.Status,
			state.Attempt,
			state.StartedAt,
			state.FinishedAt,
			state.Problem,
			(TStatus?)_registry.Read(_job.Spec.Status, run.Progress)
		);
	}

	/// <summary>Waits until the run ends and gives what it made. Throws <see cref="JobFailedException"/> when it did not succeed.</summary>
	public async Task<TOut> Result(CancellationToken cancellation = default) =>
		(TOut)_registry.Read(_job.Spec.Output, (await _client.Await(Id, cancellation).ConfigureAwait(false)).Result)!;

	/// <inheritdoc cref="IJobs.Cancel"/>
	public Task<bool> Cancel(CancellationToken cancellation = default) => _client.Cancel(Id, cancellation);
}

internal sealed class JobClient(JobRegistry registry, IJobStore store, IJobEngine engine, TimeProvider time, JobOptions options) : IJobs
{
	public async Task<JobHandle> Start(JobKey key, TimeSpan? after = null, string? owner = null, CancellationToken cancellation = default) =>
		new(this, await Record(key.Module, key.Name, JobKind.FireAndForget, null, after, owner, cancellation).ConfigureAwait(false));

	public async Task<JobHandle> Start<TIn>(
		JobKey<TIn> key,
		TIn input,
		TimeSpan? after = null,
		string? owner = null,
		CancellationToken cancellation = default
	) => new(this, await Record(key.Module, key.Name, JobKind.FireAndForget, input, after, owner, cancellation).ConfigureAwait(false));

	public async Task<JobHandle<TOut>> Start<TIn, TOut>(
		JobKey<TIn, TOut> key,
		TIn input,
		TimeSpan? after = null,
		string? owner = null,
		CancellationToken cancellation = default
	)
	{
		var id = await Record(key.Module, key.Name, JobKind.Background, input, after, owner, cancellation).ConfigureAwait(false);
		return new JobHandle<TOut>(this, registry, registry.Require(key.Module, key.Name), id);
	}

	public async Task<JobHandle<TStatus, TOut>> Start<TIn, TStatus, TOut>(
		JobKey<TIn, TStatus, TOut> key,
		TIn input,
		TimeSpan? after = null,
		string? owner = null,
		CancellationToken cancellation = default
	)
	{
		var id = await Record(key.Module, key.Name, JobKind.Background, input, after, owner, cancellation).ConfigureAwait(false);
		return new JobHandle<TStatus, TOut>(this, registry, registry.Require(key.Module, key.Name), id);
	}

	public JobHandle Get(JobKey key, JobRunId id) => new(this, id);

	public JobHandle Get<TIn>(JobKey<TIn> key, JobRunId id) => new(this, id);

	public JobHandle<TOut> Get<TIn, TOut>(JobKey<TIn, TOut> key, JobRunId id) => new(this, registry, registry.Require(key.Module, key.Name), id);

	public JobHandle<TStatus, TOut> Get<TIn, TStatus, TOut>(JobKey<TIn, TStatus, TOut> key, JobRunId id) =>
		new(this, registry, registry.Require(key.Module, key.Name), id);

	public async Task<JobRun?> Find(JobRunId id, CancellationToken cancellation = default) => await store.Get(id, cancellation).ConfigureAwait(false);

	public async Task<JobPage> List(JobQuery query, CancellationToken cancellation = default) => await store.List(query, cancellation).ConfigureAwait(false);

	public async Task<bool> Cancel(JobRunId id, CancellationToken cancellation = default)
	{
		var cancelled = await store.TryCancel(id, time.GetUtcNow(), cancellation).ConfigureAwait(false);
		if (cancelled)
			await engine.Cancelled(id, cancellation).ConfigureAwait(false);
		return cancelled;
	}

	internal static JobState State(JobRun run) => new(run.Id, run.Status, run.Attempt, run.StartedAt, run.FinishedAt, run.Problem);

	internal async Task<JobRun> Require(JobRunId id, CancellationToken cancellation) =>
		await store.Get(id, cancellation).ConfigureAwait(false) ??
			throw new InvalidOperationException($"There is no run {id}: it never was, or the retention of finished runs removed it.");

	// waits for the run to end: the store is asked until it has, as the engine may be in another process
	internal async Task<JobRun> Await(JobRunId id, CancellationToken cancellation)
	{
		while (true)
		{
			var run = await Require(id, cancellation).ConfigureAwait(false);
			if (run.Status.IsFinished())
			{
				return run.Status == JobStatus.Succeeded ? run : throw new JobFailedException(id, run.Status, run.Problem);
			}
			await Task.Delay(options.Poll < TimeSpan.FromMilliseconds(50) ? options.Poll : TimeSpan.FromMilliseconds(50), time, cancellation).ConfigureAwait(
				false
			);
		}
	}

	// for an action that starts the job its key names: the input is the body that was read, boxed
	internal Task<JobRunId> StartBoxed(Type module, string name, object? input, string? owner, CancellationToken cancellation) =>
		Record(
			module,
			name,
			registry.Require(module, name).Spec.Kind == JobKind.FireAndForget ? JobKind.FireAndForget : JobKind.Background,
			input,
			null,
			owner,
			cancellation
		);

	private async Task<JobRunId> Record(Type module, string name, JobKind kind, object? input, TimeSpan? after, string? owner, CancellationToken cancellation)
	{
		var job = registry.Require(module, name);
		if (job.Spec.Kind != kind && !(kind == JobKind.FireAndForget && job.Spec.Kind == JobKind.Scheduled && job.Spec.Input is null))
			throw new InvalidOperationException($"{job.Key} is a {job.Spec.Kind} job and cannot be started as a {kind} one.");
		if (after is { } wait && wait < TimeSpan.Zero)
			throw new ArgumentOutOfRangeException(nameof(after), "A job cannot start before now.");
		var now = time.GetUtcNow();
		var run = new JobRun
		{
			Id = JobRunId.New(),
			Module = job.Module,
			Job = job.Name,
			Status = JobStatus.Pending,
			CreatedAt = now,
			ScheduledFor = now + (after ?? TimeSpan.Zero),
			RunAt = now + (after ?? TimeSpan.Zero),
			Input = registry.Write(job.Spec.Input, input),
			Owner = owner
		};
		await store.Create(run, cancellation).ConfigureAwait(false);
		await engine.Started(run, cancellation).ConfigureAwait(false);
		return run.Id;
	}
}
