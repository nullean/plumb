using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Nullean.Plumb.Tests;

public sealed record ExportRequest(string Name, int Rows)
{
	// an action's body is read into a value that starts empty
	public ExportRequest() : this("", 0)
	{ }
}

public sealed record ExportFile(string Name, int Bytes);

public sealed record ImportProgress(int Done, int Total);

public sealed record Welcome(string To)
{
	public Welcome() : this("")
	{ }
}

public sealed record Dossier
{
	public Guid Id { get; init; }
	public string Title { get; init; } = "";
}

[JsonSerializable(typeof(ExportRequest))]
[JsonSerializable(typeof(ExportFile))]
[JsonSerializable(typeof(ImportProgress))]
[JsonSerializable(typeof(Welcome))]
[JsonSerializable(typeof(Dossier))]
[JsonSerializable(typeof(IReadOnlyList<Dossier>))]
internal sealed partial class JobJson : JsonSerializerContext;

/// <summary>What the jobs of a test call: it records what ran, and what a test arranges to fail or wait.</summary>
[PlumbService(PlumbLifetime.Singleton)]
public sealed class Ledger
{
	private readonly List<string> _log = [];
	private readonly Lock _lock = new();

	public int Fail { get; set; }

	public TaskCompletionSource? Gate { get; set; }

	public IReadOnlyList<string> Log
	{
		get
		{
			lock (_lock)
				return [.. _log];
		}
	}

	public IReadOnlyList<string> Of(string entry) => [.. Log.Where(l => l == entry)];

	public void Add(string entry)
	{
		lock (_lock)
			_log.Add(entry);
	}
}

public sealed class LedgerJobs : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f)
	{
		_ = f.FireAndForget("ping").Use((l, _) => l.Add("ping"));
		_ = f.FireAndForget<Welcome>("welcome").Use((l, mail, _) => l.Add("welcome:" + mail.To));
		_ = f.Background<ExportRequest, ExportFile>("export").Use((l, request, run) =>
		{
			l.Add($"export:{request.Name}:{run.Attempt}");
			return new ExportFile(request.Name, request.Rows * 10);
		});
		_ = f
			.Background<ExportRequest, ExportFile>("flaky")
			.Retry(3, Backoff.Fixed(TimeSpan.FromSeconds(30)))
			.Use((l, request, run) =>
			{
				l.Add($"flaky:{run.Attempt}");
				if (l.Fail-- > 0)
					throw new InvalidOperationException("boom");
				return new ExportFile(request.Name, 1);
			});
		_ = f
			.Background<ExportRequest, ExportFile>("refuse")
			.Retry(5)
			.Use((l, request, run) =>
			{
				l.Add($"refuse:{run.Attempt}");
				throw new JobProblemException("That name is taken.", "Pick another.");
			});
		_ = f
			.Background<ExportRequest, ExportFile>("hang")
			.Timeout(TimeSpan.FromSeconds(10))
			.Retry(2)
			.UseAsync(async (l, request, run) =>
			{
				l.Add($"hang:{run.Attempt}");
				await Task.Delay(Timeout.Infinite, run.Cancel);
				return new ExportFile("", 0);
			});
		_ = f.Background<ExportRequest, ImportProgress, ExportFile>("import").UseAsync(async (l, request, run) =>
		{
			await run.Report(new ImportProgress(1, 2));
			await (l.Gate?.Task ?? Task.CompletedTask).WaitAsync(run.Cancel);
			await run.Report(new ImportProgress(2, 2));
			return new ExportFile(request.Name, 2);
		});
		_ = f
			.FireAndForget("limited")
			.Concurrency(1)
			.UseAsync(async (l, run) =>
			{
				l.Add("limited:start");
				await (l.Gate?.Task ?? Task.CompletedTask).WaitAsync(run.Cancel);
			});
	}
}

public sealed class LedgerSchedules : Module<Ledger>
{
	protected override void Configure(ModuleBuilder<Ledger> f)
	{
		_ = f.Schedule("tick", CronExpression.EveryMinutes(5)).Use(l => l.Add("tick"));
		_ = f.Schedule("slow", "* * * * *").UseAsync(async (l, run) =>
		{
			l.Add("slow:start");
			await (l.Gate?.Task ?? Task.CompletedTask).WaitAsync(run.Cancel);
			l.Add("slow:end");
		});
		_ = f
			.Schedule("overlapping", "* * * * *")
			.AllowOverlap()
			.UseAsync(async (l, run) =>
			{
				l.Add("overlapping:start");
				await (l.Gate?.Task ?? Task.CompletedTask).WaitAsync(run.Cancel);
			});
	}
}

/// <summary>An app of one job module with a clock the test moves. Several instances can share one store, as nodes of one deployment do.</summary>
public sealed class JobRig : IAsyncDisposable
{
	private readonly ServiceProvider _provider;

	public JobRig(Action<JobOptions>? options = null, IJobStore? store = null, FakeTimeProvider? time = null, Ledger? ledger = null, bool schedules = false)
	{
		Time = time ?? new FakeTimeProvider(new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero));
		Ledger = ledger ?? new Ledger();
		var services = new ServiceCollection();
		_ = services.AddLogging(l => l.SetMinimumLevel(LogLevel.Warning));
		_ = services.AddSingleton<TimeProvider>(Time);
		_ = services.AddSingleton(Ledger);
		if (store is not null)
			_ = services.AddSingleton(store);
		_ = services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(JobJson.Default));
		_ = services.AddSingleton(new ServiceModuleRegistration(new LedgerJobs()));
		if (schedules)
			_ = services.AddSingleton(new ServiceModuleRegistration(new LedgerSchedules()));
		_ = PlumbBuilder.Create(services).AddJobs(o =>
		{
			o.Run = false;
			options?.Invoke(o);
		});
		_provider = services.BuildServiceProvider();
		Engine = _provider.GetRequiredService<InProcessJobEngine>();
		Jobs = _provider.GetRequiredService<IJobs>();
		Store = _provider.GetRequiredService<IJobStore>();
		_ = Engine.Register([]).AsTask();
	}

	public FakeTimeProvider Time { get; }
	public Ledger Ledger { get; }
	public InProcessJobEngine Engine { get; }
	public IJobs Jobs { get; }
	public IJobStore Store { get; }

	/// <summary>Runs what is due, and what that makes due at the same time.</summary>
	public Task<int> Run() => Engine.RunDue();

	/// <summary>Moves the clock, then runs what is due.</summary>
	public async Task<int> Advance(TimeSpan by)
	{
		Time.Advance(by);
		return await Engine.RunDue();
	}

	public async Task<JobRun> Get(JobRunId id) => (await Jobs.Find(id))!;

	public async Task<IReadOnlyList<JobRun>> Runs(string job) => (await Jobs.List(new JobQuery(Job: job, Limit: 500))).Items;

	public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
