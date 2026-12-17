using AwesomeAssertions;

namespace Nullean.Plumb.SourceGenerators.Tests;

public class JobGeneratorTests
{
	private const string Types =
		"""
		public sealed record Req(string Name);
		public sealed record Out(int Size);
		public sealed record Step(int Done);
		public sealed class Reports { }
		""";

	// a module with only jobs: Module<TService>
	private static string Jobs(string configure, string name = "ReportJobs") =>
		$$"""
		{{Types}}
		public sealed class {{name}} : Module<Reports>
		{
			protected override void Configure(ModuleBuilder<Reports> f)
			{
				{{configure}}
			}
		}
		""";

	private const string Json =
		"""

		[System.Text.Json.Serialization.JsonSerializable(typeof(Req))]
		public sealed partial class Context : System.Text.Json.Serialization.JsonSerializerContext
		{
			public Context() : base(null) { }
			protected override System.Text.Json.JsonSerializerOptions? GeneratedSerializerOptions => null;
			public override System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(Type type) => null;
		}
		public static class Startup { public static void Run(PlumbBuilder b) => b.AddJson(); }
		""";

	[Test]
	public async Task A_module_of_jobs_gets_a_typed_key_for_each_job_that_compiles()
	{
		var run = Host.Generate(
			Jobs(
				"""
				f.Schedule("nightly-purge", CronExpression.Daily(3)).Use(s => { });
				f.Schedule("poll", "*/5 * * * *").Use(s => { });
				f.FireAndForget("reindex").Use((s, run) => { });
				f.FireAndForget<Req>("welcome").Use((s, input, run) => { });
				f.Background<Req, Out>("export").Use((s, input, run) => new Out(1));
				f.Background<Req, Step, Out>("import").Use((s, input, run) => new Out(1));
				"""
			) +
				"""

			public static class Check
			{
				public static JobKey A => ReportJobsKeys.NightlyPurge;
				public static JobKey B => ReportJobsKeys.Poll;
				public static JobKey C => ReportJobsKeys.Reindex;
				public static JobKey<Req> D => ReportJobsKeys.Welcome;
				public static JobKey<Req, Out> E => ReportJobsKeys.Export;
				public static JobKey<Req, Step, Out> F => ReportJobsKeys.Import;
			}
			"""
		);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("class ReportJobsKeys").And.Contain("new(typeof(global::ReportJobs), \"nightly-purge\")");
		await Task.CompletedTask;
	}

	[Test]
	public async Task The_service_of_a_module_of_jobs_is_registered_with_the_module()
	{
		var run = Host.Generate(Jobs("f.FireAndForget(\"reindex\").Use((s, run) => { });"));

		run
			.Generated
			.Should()
			.Contain("TryAddScoped<global::Reports>(services);")
			.And
			.Contain("if (select.Includes(typeof(global::ReportJobs)))")
			.And
			.Contain("new global::Nullean.Plumb.ServiceModuleRegistration(new global::ReportJobs())");
		run.Errors.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_module_of_jobs_can_be_chosen_by_the_host()
	{
		var run = Host.Generate(Jobs("f.FireAndForget(\"reindex\").Use((s, run) => { });"));

		run.Generated.Should().Contain("ModuleMapping.Selection(app, typeof(global::ReportJobs)");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.FireAndForget(\"Reindex Now\").Use((s, run) => { });")]
	[Arguments("var name = System.Environment.MachineName; f.FireAndForget(name).Use((s, run) => { });")]
	[Arguments("f.FireAndForget(\"-reindex\").Use((s, run) => { });")]
	[Arguments("f.Schedule(\"a--b\", \"* * * * *\").Use(s => { });")]
	public async Task A_job_name_that_is_not_a_plain_literal_is_PLMB023(string configure)
	{
		var run = Host.Generate(Jobs(configure));

		run.Ids.Should().Equal("PLMB023");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_job_declared_twice_is_PLMB024()
	{
		var run = Host.Generate(Jobs("f.FireAndForget(\"reindex\").Use((s, run) => { }); f.Schedule(\"reindex\", \"* * * * *\").Use(s => { });"));

		run.Ids.Should().Equal("PLMB024");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Schedule(\"x\", \"* * * *\").Use(s => { });", "needs 5 fields")]
	[Arguments("f.Schedule(\"x\", \"61 * * * *\").Use(s => { });", "minute")]
	[Arguments("f.Schedule(\"x\", CronExpression.Parse(\"0 0 32 * *\")).Use(s => { });", "day-of-month")]
	[Arguments("f.Schedule(\"x\", \"0 0 ? * *\").Use(s => { });", "?")]
	public async Task A_cron_literal_that_cannot_be_read_is_PLMB025_with_the_reason(string configure, string reason)
	{
		var run = Host.Generate(Jobs(configure));

		run.Diagnostics.Should().ContainSingle(d => d.Id == "PLMB025").Which.GetMessage().Should().Contain(reason);
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Schedule(\"x\", \"0 3 * * MON-FRI\").Use(s => { });")]
	[Arguments("f.Schedule(\"x\", \"*/15 8-18 * JAN,JUL 1-5\").Use(s => { });")]
	[Arguments("var text = System.Environment.MachineName; f.Schedule(\"x\", text).Use(s => { });")]
	public async Task A_cron_that_reads_or_is_not_a_literal_is_not_reported(string configure)
	{
		var run = Host.Generate(Jobs(configure));

		run.Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_type_a_job_uses_missing_from_the_JSON_context_is_PLMB005()
	{
		var run = Host.Generate(Jobs("f.Background<Req, Step, Out>(\"import\").Use((s, input, run) => new Out(1));") + Json);

		var missing = run.Diagnostics.Where(d => d.Id == "PLMB005").Select(d => d.GetMessage()).ToList();
		missing.Should().HaveCount(2);
		missing.Should().Contain(m => m.Contains("Step")).And.Contain(m => m.Contains("Out"));
		await Task.CompletedTask;
	}

	[Test]
	public async Task Two_modules_of_jobs_each_get_their_own_keys()
	{
		var source = Jobs("f.FireAndForget(\"reindex\").Use((s, run) => { });") +
			"""

			public sealed class MailJobs : Module<Reports>
			{
				protected override void Configure(ModuleBuilder<Reports> f) => f.FireAndForget("reindex").Use((s, run) => { });
			}
			""";

		var run = Host.Generate(source);

		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("class ReportJobsKeys").And.Contain("class MailJobsKeys");
		await Task.CompletedTask;
	}
}
