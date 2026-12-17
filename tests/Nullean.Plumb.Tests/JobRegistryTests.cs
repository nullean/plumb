using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

public sealed record Unlisted(int Value);

// the generator reads these through `f`, and stops the build for what is wrong in them; read through an alias, they reach the checks of the app's start
public sealed class BadNameJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f)
	{
		var g = f;
		_ = g.FireAndForget("Bad Name").Use((_, _) =>
		{ });
	}
}

public sealed class DuplicateJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f)
	{
		var g = f;
		_ = g.FireAndForget("same").Use((_, _) =>
		{ });
		_ = g.Schedule("same", CronExpression.Hourly()).Use(_ =>
		{ });
	}
}

public sealed class NoBodyJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f) => f.FireAndForget("empty");
}

public sealed class UnlistedJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f)
	{
		var g = f;
		_ = g.FireAndForget<Unlisted>("unlisted").Use((_, _, _) =>
		{ });
	}
}

public sealed class TwiceJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f) =>
		f
			.FireAndForget("twice")
			.Use((_, _) =>
			{ })
			.Use((_, _) =>
			{ });
}

/// <summary>Records what the engine is told when the app starts: what a facade engine over another tool would be given.</summary>
internal sealed class CapturingEngine : IJobEngine
{
	public IReadOnlyList<JobInfo> Jobs { get; private set; } = [];

	public JobCapabilities Capabilities { get; set; } = JobCapabilities.All;

	public ValueTask Register(IReadOnlyList<JobInfo> jobs, CancellationToken cancellation = default)
	{
		Jobs = jobs;
		return ValueTask.CompletedTask;
	}

	public ValueTask Started(JobRun run, CancellationToken cancellation = default) => ValueTask.CompletedTask;

	public ValueTask Cancelled(JobRunId id, CancellationToken cancellation = default) => ValueTask.CompletedTask;
}

internal sealed class TestEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
{
	public string EnvironmentName { get; set; } = "Test";
	public string ApplicationName { get; set; } = "Test";
	public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
	public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}

public class JobRegistryTests
{
	// starts the hosted services of the jobs, as the host does, over an engine that says what it was told
	private static async Task<IReadOnlyList<JobInfo>> Start(JobCapabilities? capabilities = null, params ServiceModule[] modules)
	{
		var engine = new CapturingEngine { Capabilities = capabilities ?? JobCapabilities.All };
		var services = new ServiceCollection();
		_ = services.AddLogging();
		_ = services.AddSingleton<IJobEngine>(engine);
		_ = services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new TestEnvironment());
		// no reflection, as an AOT app has none: a type is known only when a context lists it
		_ = services.ConfigureHttpJsonOptions(o =>
		{
			o.SerializerOptions.TypeInfoResolverChain.Clear();
			o.SerializerOptions.TypeInfoResolverChain.Add(JobJson.Default);
		});
		foreach (var module in modules)
			_ = services.AddSingleton(new ServiceModuleRegistration(module));
		_ = PlumbBuilder.Create(services).AddJobs(o => o.Run = false);
		await using var provider = services.BuildServiceProvider();
		foreach (var hosted in provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Where(h => h.GetType().Name == "JobStartup"))
			await hosted.StartAsync(CancellationToken.None);
		return engine.Jobs;
	}

	private static Task<IReadOnlyList<JobInfo>> Start(params ServiceModule[] modules) => Start(null, modules);

	[Test]
	public async Task Well_declared_jobs_are_all_told_to_the_engine()
	{
		var jobs = await Start(new LedgerJobs(), new LedgerSchedules());

		jobs
			.Select(j => $"{j.Module}/{j.Name}")
			.Should()
			.BeEquivalentTo(
				"LedgerJobs/ping",
				"LedgerJobs/limited",
				"LedgerJobs/welcome",
				"LedgerJobs/export",
				"LedgerJobs/flaky",
				"LedgerJobs/refuse",
				"LedgerJobs/hang",
				"LedgerJobs/import",
				"LedgerSchedules/tick",
				"LedgerSchedules/slow",
				"LedgerSchedules/overlapping"
			);
	}

	[Test]
	public async Task What_a_job_was_declared_with_is_told_to_the_engine()
	{
		var jobs = (await Start(new LedgerJobs())).ToDictionary(j => j.Name);

		jobs["flaky"].MaxAttempts.Should().Be(3);
		jobs["flaky"].Backoff.Delay(1).Should().Be(TimeSpan.FromSeconds(30));
		jobs["hang"].Timeout.Should().Be(TimeSpan.FromSeconds(10));
		jobs["hang"].MaxAttempts.Should().Be(2);
		jobs["limited"].Concurrency.Should().Be(1);
		jobs["export"].Kind.Should().Be(JobKind.Background);
		jobs["ping"].Kind.Should().Be(JobKind.FireAndForget);
		jobs["ping"].MaxAttempts.Should().Be(1, "a job gets one attempt unless it says more");
	}

	[Test]
	public async Task A_schedule_tells_its_cron_zone_and_overlap()
	{
		var jobs = (await Start(new LedgerSchedules())).ToDictionary(j => j.Name);

		jobs["tick"].Kind.Should().Be(JobKind.Scheduled);
		jobs["tick"].Cron.Should().Be(CronExpression.EveryMinutes(5));
		jobs["tick"].TimeZone.Should().Be(TimeZoneInfo.Utc);
		jobs["tick"].AllowOverlap.Should().BeFalse();
		jobs["overlapping"].AllowOverlap.Should().BeTrue();
	}

	[Test]
	public async Task A_name_that_is_not_lower_case_words_and_dashes_stops_the_app()
	{
		var act = async () => await Start(new BadNameJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*BadNameJobs/Bad Name*lower-case*");
	}

	[Test]
	public async Task A_job_declared_twice_stops_the_app_naming_it()
	{
		var act = async () => await Start(new DuplicateJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*DuplicateJobs/same*twice*");
	}

	[Test]
	public async Task A_job_without_code_stops_the_app_naming_it()
	{
		var act = async () => await Start(new NoBodyJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*NoBodyJobs/empty*Use or UseAsync*");
	}

	[Test]
	public async Task A_job_given_code_twice_is_refused_where_it_is_written()
	{
		var act = async () => await Start(new TwiceJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*given a body twice*");
	}

	[Test]
	public async Task A_type_the_JSON_options_cannot_carry_stops_the_app_with_the_fix()
	{
		var act = async () => await Start(new UnlistedJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*UnlistedJobs/unlisted*Unlisted*JsonSerializable*");
	}

	[Test]
	public async Task Two_modules_with_one_name_stop_the_app()
	{
		var act = async () => await Start(new LedgerJobs(), new Other.LedgerJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*both are called 'LedgerJobs'*");
	}

	[Test]
	public async Task A_job_the_engine_cannot_do_stops_the_app_naming_the_job_and_the_gap()
	{
		var act = async () => await Start(JobCapabilities.Cron | JobCapabilities.NoOverlap, new LedgerJobs());

		(await act.Should().ThrowAsync<InvalidOperationException>())
			.WithMessage("*LedgerJobs/flaky*Retry*")
			.And
			.Message
			.Should()
			.Contain("LedgerJobs/hang")
			.And
			.Contain("Timeout");
	}

	[Test]
	public async Task An_engine_that_does_what_the_jobs_ask_starts()
	{
		var jobs = await Start(JobCapabilities.Cron | JobCapabilities.NoOverlap, new LedgerSchedules());

		jobs.Should().HaveCount(3);
	}
}
