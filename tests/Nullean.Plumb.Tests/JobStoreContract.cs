using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>
/// What every <see cref="ILeasingJobStore"/> must do. A store over a database inherits this class, returns itself from <see cref="Create"/> and runs it
/// as it is: the engine relies on each of these.
/// </summary>
public abstract class JobStoreContract
{
	private static readonly DateTimeOffset T0 = new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);

	protected abstract ILeasingJobStore Create();

	protected static JobRun Run(string job = "export", DateTimeOffset? at = null, JobStatus status = JobStatus.Pending, string module = "M") =>
		new() { Id = JobRunId.New(), Module = module, Job = job, Status = status, CreatedAt = at ?? T0, ScheduledFor = at ?? T0, RunAt = at ?? T0 };

	private static JobClaim Claim(string instance = "a", DateTimeOffset? now = null, params string[] jobs) =>
		new(jobs.Length == 0 ? ["M/export"] : jobs, instance, now ?? T0, TimeSpan.FromSeconds(30));

	[Test]
	public async Task A_created_run_is_found_by_its_id()
	{
		var store = Create();
		var run = Run();

		await store.Create(run);

		(await store.Get(run.Id)).Should().Be(run);
		(await store.Get(JobRunId.New())).Should().BeNull();
	}

	[Test]
	public async Task A_run_cannot_be_created_twice()
	{
		var store = Create();
		var run = Run();
		await store.Create(run);

		var again = async () => await store.Create(run);

		await again.Should().ThrowAsync<InvalidOperationException>();
	}

	[Test]
	public async Task A_run_is_replaced_when_it_exists()
	{
		var store = Create();
		var run = Run();
		(await store.Update(run)).Should().BeFalse("there is no such run yet");
		await store.Create(run);

		(await store.Update(run with { Progress = "{}" })).Should().BeTrue();

		(await store.Get(run.Id))!.Progress.Should().Be("{}");
	}

	[Test]
	public async Task Runs_are_listed_newest_first_in_pages()
	{
		var store = Create();
		var runs = Enumerable.Range(0, 7).Select(i => Run(at: T0.AddMinutes(i))).ToList();
		foreach (var run in runs)
			await store.Create(run);

		var first = await store.List(new JobQuery(Limit: 3));
		var second = await store.List(new JobQuery(Limit: 3, Cursor: first.Next));
		var third = await store.List(new JobQuery(Limit: 3, Cursor: second.Next));

		first.Items.Select(r => r.Id).Should().Equal(runs.AsEnumerable().Reverse().Take(3).Select(r => r.Id));
		first.Next.Should().NotBeNull();
		second.Items.Should().HaveCount(3);
		third.Items.Should().ContainSingle();
		third.Next.Should().BeNull("it is the last page");
		first.Items.Concat(second.Items).Concat(third.Items).Select(r => r.Id).Should().OnlyHaveUniqueItems().And.HaveCount(7);
	}

	[Test]
	public async Task A_list_is_narrowed_by_job_status_and_owner()
	{
		var store = Create();
		var ada = Run("export") with { Owner = "ada" };
		var bob = Run("export") with { Owner = "bob", Status = JobStatus.Succeeded, FinishedAt = T0 };
		var other = Run("import");
		foreach (var run in new[] { ada, bob, other })
			await store.Create(run);

		(await store.List(new JobQuery(Job: "export"))).Items.Should().HaveCount(2);
		(await store.List(new JobQuery(Owner: "ada"))).Items.Should().ContainSingle().Which.Id.Should().Be(ada.Id);
		(await store.List(new JobQuery(Status: JobStatus.Succeeded))).Items.Should().ContainSingle().Which.Id.Should().Be(bob.Id);
		(await store.List(new JobQuery(Module: "Nobody"))).Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_run_that_has_not_started_is_cancelled_outright()
	{
		var store = Create();
		var run = Run();
		await store.Create(run);

		(await store.TryCancel(run.Id, T0.AddMinutes(1))).Should().BeTrue();

		var cancelled = (await store.Get(run.Id))!;
		cancelled.Status.Should().Be(JobStatus.Cancelled);
		cancelled.FinishedAt.Should().Be(T0.AddMinutes(1));
		(await store.TryCancel(run.Id, T0)).Should().BeFalse("it ended already");
		(await store.TryCancel(JobRunId.New(), T0)).Should().BeFalse("there is no such run");
	}

	[Test]
	public async Task A_run_that_is_running_is_marked_to_stop_and_goes_on_until_its_worker_ends_it()
	{
		var store = Create();
		await store.Create(Run());
		var taken = (await store.TryClaimNext(Claim()))!;

		(await store.TryCancel(taken.Id, T0)).Should().BeTrue();

		var marked = (await store.Get(taken.Id))!;
		marked.Status.Should().Be(JobStatus.Running);
		marked.CancelRequested.Should().BeTrue();
		(await store.Heartbeat(taken.Id, "a", T0.AddMinutes(1)))!.CancelRequested.Should().BeTrue("the worker learns it from the heartbeat");
	}

	[Test]
	public async Task Finished_runs_are_removed_and_running_ones_are_not()
	{
		var store = Create();
		var done = Run() with { Status = JobStatus.Succeeded, FinishedAt = T0 };
		var pending = Run();
		await store.Create(done);
		await store.Create(pending);

		(await store.Remove(T0.AddMinutes(1))).Should().Be(1);

		(await store.Get(done.Id)).Should().BeNull();
		(await store.Get(pending.Id)).Should().NotBeNull();
	}

	[Test]
	public async Task The_next_run_is_the_one_that_is_due_first()
	{
		var store = Create();
		var later = Run(at: T0.AddMinutes(5));
		var first = Run(at: T0.AddMinutes(1));
		var notYet = Run(at: T0.AddHours(1));
		foreach (var run in new[] { later, first, notYet })
			await store.Create(run);

		var one = await store.TryClaimNext(Claim(now: T0.AddMinutes(10)));
		var two = await store.TryClaimNext(Claim(now: T0.AddMinutes(10)));
		var none = await store.TryClaimNext(Claim(now: T0.AddMinutes(10)));

		one!.Id.Should().Be(first.Id);
		two!.Id.Should().Be(later.Id);
		none.Should().BeNull("the last is not due");
		one.Status.Should().Be(JobStatus.Running);
		one.Attempt.Should().Be(1);
		one.Instance.Should().Be("a");
		one.LeaseUntil.Should().Be(T0.AddMinutes(10).AddSeconds(30));
	}

	[Test]
	public async Task Only_the_jobs_asked_for_are_claimed()
	{
		var store = Create();
		await store.Create(Run("import"));

		(await store.TryClaimNext(Claim(jobs: "M/export"))).Should().BeNull();
		(await store.TryClaimNext(Claim(jobs: "M/import"))).Should().NotBeNull();
	}

	[Test]
	public async Task A_retrying_run_is_claimed_only_from_its_time()
	{
		var store = Create();
		await store.Create(Run(status: JobStatus.Retrying) with { RunAt = T0.AddMinutes(1), Attempt = 1 });

		(await store.TryClaimNext(Claim(now: T0))).Should().BeNull();
		(await store.TryClaimNext(Claim(now: T0.AddMinutes(1))))!.Attempt.Should().Be(2);
	}

	[Test]
	public async Task A_run_that_is_held_is_not_claimed_until_its_lease_runs_out()
	{
		var store = Create();
		await store.Create(Run());
		var held = await store.TryClaimNext(Claim("a"));

		(await store.TryClaimNext(Claim("b", T0.AddSeconds(30)))).Should().BeNull("the lease ends after the 30 seconds");
		var taken = await store.TryClaimNext(Claim("b", T0.AddSeconds(31)));

		taken!.Id.Should().Be(held!.Id);
		taken.Instance.Should().Be("b");
		taken.Attempt.Should().Be(2);
		(await store.Heartbeat(held.Id, "a", T0.AddHours(1))).Should().BeNull("the hold is lost");
		(await store.TryUpdate(held with { Progress = "stale" }, "a")).Should().BeFalse("a worker that lost its hold writes nothing");
		(await store.Get(held.Id))!.Progress.Should().BeNull();
	}

	[Test]
	public async Task A_heartbeat_extends_the_hold()
	{
		var store = Create();
		await store.Create(Run());
		var held = (await store.TryClaimNext(Claim("a")))!;

		(await store.Heartbeat(held.Id, "a", T0.AddMinutes(10)))!.LeaseUntil.Should().Be(T0.AddMinutes(10));

		(await store.TryClaimNext(Claim("b", T0.AddMinutes(5)))).Should().BeNull();
	}

	[Test]
	public async Task A_holder_writes_its_run_and_nobody_else_does()
	{
		var store = Create();
		await store.Create(Run());
		var held = (await store.TryClaimNext(Claim("a")))!;

		(await store.TryUpdate(held with { Progress = "1" }, "a")).Should().BeTrue();
		(await store.TryUpdate(held with { Progress = "2" }, "b")).Should().BeFalse();

		(await store.Get(held.Id))!.Progress.Should().Be("1");
	}

	[Test]
	public async Task A_cancel_request_is_not_lost_when_the_worker_writes()
	{
		var store = Create();
		await store.Create(Run());
		var held = (await store.TryClaimNext(Claim("a")))!;
		_ = await store.TryCancel(held.Id, T0);

		_ = await store.TryUpdate(held with { Progress = "x" }, "a");

		(await store.Get(held.Id))!.CancelRequested.Should().BeTrue();
	}

	[Test]
	public async Task A_time_of_a_schedule_is_claimed_once()
	{
		var store = Create();

		(await store.TryClaimFire(Run("tick"), allowOverlap: false)).Should().BeTrue();
		(await store.TryClaimFire(Run("tick"), allowOverlap: false)).Should().BeFalse("the time was fired already");
		(await store.TryClaimFire(Run("tick", T0.AddMinutes(1)) with { Status = JobStatus.Pending }, allowOverlap: true)).Should().BeTrue();
		(await store.List(new JobQuery(Job: "tick"))).Items.Should().HaveCount(2);
	}

	[Test]
	public async Task A_time_is_skipped_for_good_when_the_last_run_has_not_ended_and_overlap_is_not_allowed()
	{
		var store = Create();
		_ = await store.TryClaimFire(Run("tick"), allowOverlap: false);

		(await store.TryClaimFire(Run("tick", T0.AddMinutes(1)), allowOverlap: false)).Should().BeFalse();

		(await store.List(new JobQuery(Job: "tick"))).Items.Should().ContainSingle();
		var held = (await store.TryClaimNext(Claim(jobs: "M/tick")))!;
		_ = await store.TryUpdate(held with { Status = JobStatus.Succeeded, FinishedAt = T0 }, "a");
		(await store.TryClaimFire(Run("tick", T0.AddMinutes(1)), allowOverlap: false)).Should().BeFalse("that time was passed over already");
		(await store.TryClaimFire(Run("tick", T0.AddMinutes(2)), allowOverlap: false)).Should().BeTrue("the run ended, so the next time fires");
	}

	[Test]
	public async Task Many_callers_claiming_one_time_make_one_run()
	{
		var store = Create();

		var claims = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(async () => await store.TryClaimFire(Run("tick"), allowOverlap: true))));

		claims.Count(c => c).Should().Be(1);
	}

	[Test]
	public async Task Many_workers_claiming_one_run_take_it_once()
	{
		var store = Create();
		await store.Create(Run());

		var claims = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(async () => await store.TryClaimNext(Claim("w" + i)))));

		claims.Count(c => c is not null).Should().Be(1);
	}
}

[InheritsTests]
public class InMemoryJobStoreTests : JobStoreContract
{
	protected override ILeasingJobStore Create() => new InMemoryJobStore();
}
