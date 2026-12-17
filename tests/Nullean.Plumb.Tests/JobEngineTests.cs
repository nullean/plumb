using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

public class JobEngineTests
{
	private static async Task Eventually(Func<bool> condition)
	{
		for (var i = 0; i < 2000 && !condition(); i++)
			await Task.Delay(5);
		condition().Should().BeTrue("the condition should have come true");
	}

	[Test]
	public async Task A_fire_and_forget_job_runs_when_the_engine_runs()
	{
		await using var rig = new JobRig();
		var handle = await rig.Jobs.Start(LedgerJobsKeys.Ping);

		(await handle.Status()).Status.Should().Be(JobStatus.Pending);
		rig.Ledger.Log.Should().BeEmpty("nothing runs until the engine does");

		_ = await rig.Run();

		rig.Ledger.Log.Should().Equal("ping");
		var state = await handle.Status();
		state.Status.Should().Be(JobStatus.Succeeded);
		state.Attempt.Should().Be(1);
		state.FinishedAt.Should().NotBeNull();
		await handle.Wait();
	}

	[Test]
	public async Task A_fire_and_forget_job_is_given_its_input()
	{
		await using var rig = new JobRig();
		_ = await rig.Jobs.Start(LedgerJobsKeys.Welcome, new Welcome("ada@example.com"));

		_ = await rig.Run();

		rig.Ledger.Log.Should().Equal("welcome:ada@example.com");
	}

	[Test]
	public async Task A_background_job_gives_back_its_result()
	{
		await using var rig = new JobRig();
		var run = await rig.Jobs.Start(LedgerJobsKeys.Export, new ExportRequest("notes", 7));

		_ = await rig.Run();

		(await run.Result()).Should().Be(new ExportFile("notes", 70));
		(await run.Status()).Status.Should().Be(JobStatus.Succeeded);
		rig.Ledger.Log.Should().Equal("export:notes:1");
	}

	[Test]
	public async Task A_handle_can_be_made_again_from_the_id()
	{
		await using var rig = new JobRig();
		var run = await rig.Jobs.Start(LedgerJobsKeys.Export, new ExportRequest("notes", 1));
		_ = await rig.Run();

		var again = rig.Jobs.Get(LedgerJobsKeys.Export, JobRunId.TryParse(run.Id.Value, out var id) ? id : throw new InvalidOperationException());

		(await again.Result()).Name.Should().Be("notes");
	}

	[Test]
	public async Task A_delayed_job_waits_for_its_time()
	{
		await using var rig = new JobRig();
		_ = await rig.Jobs.Start(LedgerJobsKeys.Ping, after: TimeSpan.FromMinutes(10));

		(await rig.Advance(TimeSpan.FromMinutes(9))).Should().Be(0);
		rig.Ledger.Log.Should().BeEmpty();

		_ = await rig.Advance(TimeSpan.FromMinutes(1));

		rig.Ledger.Log.Should().Equal("ping");
	}

	[Test]
	public async Task A_job_cannot_be_started_before_now()
	{
		await using var rig = new JobRig();

		var start = async () => await rig.Jobs.Start(LedgerJobsKeys.Ping, after: TimeSpan.FromSeconds(-1));

		await start.Should().ThrowAsync<ArgumentOutOfRangeException>();
	}

	[Test]
	public async Task A_job_of_another_kind_is_refused()
	{
		await using var rig = new JobRig();

		var start = async () => await rig.Jobs.Start(new JobKey(typeof(LedgerJobs), "export"));

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*export*Background*");
	}

	[Test]
	public async Task A_job_nobody_declared_is_refused_with_the_name()
	{
		await using var rig = new JobRig();

		var start = async () => await rig.Jobs.Start(new JobKey(typeof(LedgerJobs), "missing"));

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*missing*LedgerJobs*");
	}

	[Test]
	public async Task A_job_that_reports_shows_its_progress_while_it_runs()
	{
		await using var rig = new JobRig();
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var run = await rig.Jobs.Start(LedgerJobsKeys.Import, new ExportRequest("big", 1));

		var pump = rig.Run();
		await Eventually(() => run.Status().Result.Progress is not null);

		var running = await run.Status();
		running.Status.Should().Be(JobStatus.Running);
		running.Progress.Should().Be(new ImportProgress(1, 2));

		rig.Ledger.Gate.SetResult();
		_ = await pump;

		(await run.Result()).Should().Be(new ExportFile("big", 2));
		(await run.Status()).Progress.Should().Be(new ImportProgress(2, 2));
	}

	[Test]
	public async Task A_failed_attempt_is_tried_again_after_the_backoff()
	{
		await using var rig = new JobRig();
		rig.Ledger.Fail = 2;
		var run = await rig.Jobs.Start(LedgerJobsKeys.Flaky, new ExportRequest("n", 1));

		_ = await rig.Run();
		var first = await run.Status();
		first.Status.Should().Be(JobStatus.Retrying);
		first.Problem!.Title.Should().Be("The job failed.");
		first.Problem.ExceptionType.Should().Be(typeof(InvalidOperationException).FullName);

		(await rig.Advance(TimeSpan.FromSeconds(29))).Should().Be(0, "the backoff is 30 seconds");
		(await rig.Advance(TimeSpan.FromSeconds(1))).Should().Be(1);
		(await run.Status()).Status.Should().Be(JobStatus.Retrying);

		_ = await rig.Advance(TimeSpan.FromSeconds(30));

		var done = await run.Status();
		done.Status.Should().Be(JobStatus.Succeeded);
		done.Attempt.Should().Be(3);
		rig.Ledger.Log.Should().Equal("flaky:1", "flaky:2", "flaky:3");
		(await run.Result()).Bytes.Should().Be(1);
	}

	[Test]
	public async Task A_job_gives_up_when_its_attempts_are_spent()
	{
		await using var rig = new JobRig();
		rig.Ledger.Fail = 99;
		var run = await rig.Jobs.Start(LedgerJobsKeys.Flaky, new ExportRequest("n", 1));

		_ = await rig.Run();
		_ = await rig.Advance(TimeSpan.FromSeconds(30));
		_ = await rig.Advance(TimeSpan.FromSeconds(30));
		_ = await rig.Advance(TimeSpan.FromSeconds(30));

		var state = await run.Status();
		state.Status.Should().Be(JobStatus.Failed);
		state.Attempt.Should().Be(3);
		rig.Ledger.Log.Should().HaveCount(3);
		var result = async () => await run.Result();
		(await result.Should().ThrowAsync<JobFailedException>()).Which.Message.Should().Contain("failed");
	}

	[Test]
	public async Task A_problem_the_job_names_is_not_tried_again()
	{
		await using var rig = new JobRig();
		var run = await rig.Jobs.Start(LedgerJobsKeys.Refuse, new ExportRequest("n", 1));

		_ = await rig.Run();

		var state = await run.Status();
		state.Status.Should().Be(JobStatus.Failed, "a problem the job names will not go away by itself");
		state.Attempt.Should().Be(1);
		state.Problem!.Title.Should().Be("That name is taken.");
		state.Problem.Detail.Should().Be("Pick another.");
		rig.Ledger.Log.Should().Equal("refuse:1");
	}

	[Test]
	public async Task An_attempt_that_takes_too_long_is_stopped_and_counted()
	{
		await using var rig = new JobRig();
		var run = await rig.Jobs.Start(LedgerJobsKeys.Hang, new ExportRequest("n", 1));

		var pump = rig.Run();
		await Eventually(() => rig.Ledger.Log.Count == 1);
		rig.Time.Advance(TimeSpan.FromSeconds(10));
		await Eventually(() => rig.Ledger.Log.Count == 2);
		rig.Time.Advance(TimeSpan.FromSeconds(10));
		_ = await pump;

		var state = await run.Status();
		state.Status.Should().Be(JobStatus.Failed);
		state.Attempt.Should().Be(2);
		state.Problem!.Title.Should().Be("The job took too long.");
	}

	[Test]
	public async Task A_run_that_has_not_started_is_cancelled_and_never_runs()
	{
		await using var rig = new JobRig();
		var run = await rig.Jobs.Start(LedgerJobsKeys.Ping);

		(await run.Cancel()).Should().BeTrue();
		_ = await rig.Run();

		(await run.Status()).Status.Should().Be(JobStatus.Cancelled);
		rig.Ledger.Log.Should().BeEmpty();
		(await run.Cancel()).Should().BeFalse("it ended already");
	}

	[Test]
	public async Task A_run_that_is_running_is_told_to_stop()
	{
		await using var rig = new JobRig();
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var run = await rig.Jobs.Start(LedgerJobsKeys.Import, new ExportRequest("n", 1));

		var pump = rig.Run();
		await Eventually(() => run.Status().Result.Progress is not null);
		(await run.Cancel()).Should().BeTrue();
		_ = await pump;

		(await run.Status()).Status.Should().Be(JobStatus.Cancelled);
	}

	[Test]
	public async Task A_schedule_fires_at_its_times()
	{
		await using var rig = new JobRig(schedules: true);

		_ = await rig.Advance(TimeSpan.FromMinutes(4));
		rig.Ledger.Of("tick").Should().BeEmpty();
		_ = await rig.Advance(TimeSpan.FromMinutes(1));
		rig.Ledger.Of("tick").Should().Equal("tick");
		_ = await rig.Advance(TimeSpan.FromMinutes(5));

		rig.Ledger.Of("tick").Should().Equal("tick", "tick");
		var runs = await rig.Runs("tick");
		runs
			.Select(r => r.ScheduledFor)
			.Should()
			.BeEquivalentTo([new DateTimeOffset(2026, 1, 5, 12, 5, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 5, 12, 10, 0, TimeSpan.Zero)]);
	}

	[Test]
	public async Task Times_missed_together_fire_once()
	{
		await using var rig = new JobRig(schedules: true);

		_ = await rig.Advance(TimeSpan.FromMinutes(31));

		rig.Ledger.Of("tick").Should().Equal("tick");
		(await rig.Runs("tick")).Single().ScheduledFor.Should().Be(new DateTimeOffset(2026, 1, 5, 12, 30, 0, TimeSpan.Zero));
	}

	[Test]
	public async Task A_schedule_does_not_start_while_its_last_run_goes_on()
	{
		await using var rig = new JobRig(schedules: true);
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		rig.Time.Advance(TimeSpan.FromMinutes(1));
		var first = rig.Run();
		await Eventually(() => rig.Ledger.Log.Contains("slow:start"));
		rig.Time.Advance(TimeSpan.FromMinutes(1));
		_ = await rig.Run().WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => 0);
		rig.Ledger.Gate.SetResult();
		_ = await first;

		(await rig.Runs("slow")).Should().ContainSingle("the second minute found the first run going");
	}

	[Test]
	public async Task A_schedule_that_allows_overlap_starts_while_its_last_run_goes_on()
	{
		await using var rig = new JobRig(schedules: true);
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		rig.Time.Advance(TimeSpan.FromMinutes(1));
		var first = rig.Run();
		await Eventually(() => rig.Ledger.Log.Count(l => l == "overlapping:start") == 1);
		rig.Time.Advance(TimeSpan.FromMinutes(1));
		var second = rig.Run();
		await Eventually(() => rig.Ledger.Log.Count(l => l == "overlapping:start") == 2);
		rig.Ledger.Gate.SetResult();
		_ = await first;
		_ = await second;

		(await rig.Runs("overlapping")).Should().HaveCount(2);
	}

	[Test]
	public async Task Two_instances_over_one_store_run_a_schedule_once_per_time()
	{
		var store = new InMemoryJobStore();
		var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero));
		await using var a = new JobRig(store: store, time: time, schedules: true);
		await using var b = new JobRig(store: store, time: time, schedules: true);

		for (var i = 0; i < 4; i++)
		{
			time.Advance(TimeSpan.FromMinutes(5));
			_ = await Task.WhenAll(a.Engine.RunDue(), b.Engine.RunDue());
		}

		(a.Ledger.Of("tick").Count + b.Ledger.Of("tick").Count).Should().Be(4, "four times came, and each ran on one instance only");
		(await a.Runs("tick")).Should().HaveCount(4);
	}

	[Test]
	public async Task A_run_whose_worker_is_gone_is_taken_over_after_the_lease()
	{
		var store = new InMemoryJobStore();
		await using var rig = new JobRig(store: store);
		rig.Ledger.Fail = 0;
		var run = await rig.Jobs.Start(LedgerJobsKeys.Flaky, new ExportRequest("n", 1));
		var taken = await store.TryClaimNext(new JobClaim(["LedgerJobs/flaky"], "dead-worker", rig.Time.GetUtcNow(), TimeSpan.FromSeconds(30)));
		taken!.Attempt.Should().Be(1);

		(await rig.Advance(TimeSpan.FromSeconds(29))).Should().Be(0, "the dead worker still holds it");
		_ = await rig.Advance(TimeSpan.FromSeconds(2));

		var state = await run.Status();
		state.Status.Should().Be(JobStatus.Succeeded);
		state.Attempt.Should().Be(2, "the attempt the dead worker made counts");
	}

	[Test]
	public async Task A_run_whose_worker_is_gone_fails_when_no_attempt_is_left()
	{
		var store = new InMemoryJobStore();
		await using var rig = new JobRig(store: store);
		var run = await rig.Jobs.Start(LedgerJobsKeys.Export, new ExportRequest("n", 1));
		_ = await store.TryClaimNext(new JobClaim(["LedgerJobs/export"], "dead-worker", rig.Time.GetUtcNow(), TimeSpan.FromSeconds(30)));

		_ = await rig.Advance(TimeSpan.FromSeconds(31));

		var state = await run.Status();
		state.Status.Should().Be(JobStatus.Failed);
		state.Problem!.Title.Should().Contain("lost");
		rig.Ledger.Log.Should().BeEmpty("the code is not run again past its attempts");
	}

	[Test]
	public async Task A_job_limited_to_one_runs_one_at_a_time()
	{
		await using var rig = new JobRig();
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_ = await rig.Jobs.Start(LedgerJobsKeys.Limited);
		_ = await rig.Jobs.Start(LedgerJobsKeys.Limited);

		var pump = rig.Run();
		await Eventually(() => rig.Ledger.Log.Count == 1);
		await Task.Delay(100);
		rig.Ledger.Log.Should().HaveCount(1, "the second waits for the first");
		rig.Ledger.Gate.SetResult();
		_ = await pump;

		rig.Ledger.Log.Should().HaveCount(2);
	}

	[Test]
	public async Task Workers_limit_how_many_runs_go_at_once()
	{
		await using var rig = new JobRig(o => o.Workers = 2);
		rig.Ledger.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		for (var i = 0; i < 3; i++)
			_ = await rig.Jobs.Start(LedgerJobsKeys.Limited);

		var pump = rig.Run();
		await Eventually(() => rig.Ledger.Log.Count >= 1);
		await Task.Delay(100);
		rig.Ledger.Log.Count.Should().BeLessThanOrEqualTo(2);
		rig.Ledger.Gate.SetResult();
		_ = await pump;

		rig.Ledger.Log.Should().HaveCount(3);
	}

	[Test]
	public async Task Finished_runs_are_removed_after_their_retention()
	{
		await using var rig = new JobRig(o => o.Retain = TimeSpan.FromDays(1));
		var run = await rig.Jobs.Start(LedgerJobsKeys.Ping);
		_ = await rig.Run();

		var removed = await rig.Store.Remove(rig.Time.GetUtcNow() + TimeSpan.FromDays(1));

		removed.Should().Be(1);
		(await rig.Jobs.Find(run.Id)).Should().BeNull();
	}

	[Test]
	public async Task Another_instance_waiting_for_a_result_sees_it()
	{
		var store = new InMemoryJobStore();
		await using var web = new JobRig(store: store);
		await using var worker = new JobRig(store: store);
		var run = await web.Jobs.Start(LedgerJobsKeys.Export, new ExportRequest("shared", 3));

		_ = await worker.Run();

		(await run.Result()).Should().Be(new ExportFile("shared", 30));
		worker.Ledger.Log.Should().Equal("export:shared:1");
		web.Ledger.Log.Should().BeEmpty();
	}
}

public class JobHostTests
{
	[Test]
	public async Task A_generated_AddModules_registers_the_jobs_and_a_host_runs_them()
	{
		var ledger = new Ledger();
		await using var host = await Nullean
			.Plumb
			.Testing
			.PlumbHost
			.StartAsync(
				b =>
				{
					_ = b.Services.AddSingleton(ledger);
					_ = b.Services.AddModules(m => m.Add<LedgerJobs>()).AddJson(JobJson.Default).AddJobs(o => o.Run = false);
				},
				app => app.MapModules()
			);

		var run = await host.Jobs.Start(LedgerJobsKeys.Export, new ExportRequest("report", 4));
		(await run.Status()).Status.Should().Be(JobStatus.Pending);
		(await host.RunJobsAsync()).Should().Be(1);

		(await run.Result()).Should().Be(new ExportFile("report", 40));
		ledger.Log.Should().Equal("export:report:1");
	}

	[Test]
	public async Task A_module_the_host_does_not_choose_declares_no_jobs()
	{
		await using var host = await Nullean
			.Plumb
			.Testing
			.PlumbHost
			.StartAsync(
				b =>
				{
					_ = b.Services.AddSingleton(new Ledger());
					_ = b.Services.AddModules(m => m.Add<LedgerJobs>()).AddJson(JobJson.Default).AddJobs(o => o.Run = false);
				},
				app => app.MapModules()
			);

		var start = async () => await host.Jobs.Start(new JobKey(typeof(LedgerSchedules), "tick"));

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*tick*LedgerSchedules*");
	}
}

public class JobScheduleStartTests
{
	[Test]
	public async Task A_schedule_can_be_started_outside_its_times()
	{
		await using var rig = new JobRig(schedules: true);

		var run = await rig.Jobs.Start(LedgerSchedulesKeys.Tick);
		_ = await rig.Run();

		rig.Ledger.Of("tick").Should().HaveCount(1);
		(await run.Status()).Status.Should().Be(JobStatus.Succeeded);
	}
}

public class JobTelemetryTests
{
	[Test]
	public async Task An_attempt_is_a_span_with_names_and_an_outcome_and_never_an_id()
	{
		var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
		using var listener = new System.Diagnostics.ActivityListener
		{
			ShouldListenTo = source => source.Name == "Nullean.Plumb",
			Sample =
				(ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System
					.Diagnostics
					.ActivitySamplingResult
					.AllDataAndRecorded,
			ActivityStopped = span => spans.Add(span)
		};
		System.Diagnostics.ActivitySource.AddActivityListener(listener);
		await using var rig = new JobRig();
		rig.Ledger.Fail = 1;
		var run = await rig.Jobs.Start(LedgerJobsKeys.Flaky, new ExportRequest("secret-name", 1));

		_ = await rig.Run();
		_ = await rig.Advance(TimeSpan.FromSeconds(30));

		var mine = spans.Where(s => s.OperationName == "plumb.ledgerjobs.job.flaky").OrderBy(s => s.StartTimeUtc).ToList();
		mine.Should().NotBeEmpty();
		var tags = mine.SelectMany(s => s.TagObjects).ToList();
		tags.Should().Contain(t => t.Key == "plumb.job" && (string?)t.Value == "flaky");
		tags.Should().Contain(t => t.Key == "plumb.outcome" && (string?)t.Value == "retry");
		tags.Should().Contain(t => t.Key == "plumb.outcome" && (string?)t.Value == "succeeded");
		tags.Select(t => t.Value?.ToString()).Should().NotContain(v => v!.Contains(run.Id.Value) || v.Contains("secret-name"));
	}
}
