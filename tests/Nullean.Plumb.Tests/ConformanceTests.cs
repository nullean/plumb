using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>The checks a module is run against, run against modules that do and do not keep to them.</summary>
public sealed class ConformanceTests
{
	private static Task<PlumbHost> Start() =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddHtml();
			},
			app => app.MapModules()
		);

	[Test]
	public async Task A_module_that_is_validated_versioned_and_returns_what_it_stored_conforms()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/mechanisms", new Mechanism { Name = "Orrery", Gears = 12 }, o => o.Versioned = true);

		report.Failed.Should().BeEmpty();
		report.Passed.Should().Contain(p => p.StartsWith("a valid create", StringComparison.Ordinal));
		report
			.Passed
			.Should()
			.Contain("an update with a stale If-Match is a 412")
			.And
			.Contain("an id nothing has is a 404")
			.And
			.Contain("a wrong Accept is a 406");
		report
			.Passed
			.Should()
			.Contain(p => p.StartsWith("no value of 'name'", StringComparison.Ordinal))
			.And
			.Contain(p => p.StartsWith("no value of 'gears'", StringComparison.Ordinal));
		report.Skipped.Should().Contain(s => s.StartsWith("an Idempotency-Key", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_patch_that_is_empty_changes_nothing_and_survives_hostile_values()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/sprockets", new Sprocket { Name = "Loom", Levers = 4 });

		report.Passed.Should().Contain("a merge patch of nothing changes nothing, and no patch value makes a 5xx");
		report.Skipped.Should().NotContain("PATCH: the module has none");
	}

	[Test]
	public async Task A_patch_that_throws_is_caught()
	{
		await using var host = await Start();

		var report = await ModuleConformance.CheckAsync(host, "/leaky", new Trinket { Name = "Loom", Levers = 4 });

		report
			.Failed
			.Should()
			.Contain(
				f => f.StartsWith("a merge patch of nothing", StringComparison.Ordinal) && f.Contains("InvalidOperationException", StringComparison.Ordinal)
			);
	}

	[Test]
	public async Task A_patch_that_answers_500_is_caught_by_its_status()
	{
		await using var host = await PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson();
		}, app =>
		{
			app.UseExceptionHandler(handler => handler.Run(context =>
			{
				context.Response.StatusCode = 500;
				return Task.CompletedTask;
			}));
			app.MapModules();
		});

		var report = await ModuleConformance.CheckAsync(host, "/leaky", new Trinket { Name = "Loom", Levers = 4 });

		report
			.Failed
			.Should()
			.Contain(f => f.StartsWith("a merge patch of nothing", StringComparison.Ordinal) && f.Contains("-1 answered 500", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_module_without_a_patch_has_it_skipped()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/mechanisms", new Mechanism { Name = "Orrery", Gears = 12 }, o => o.Versioned = true);

		report.Skipped.Should().Contain("PATCH: the module has none");
	}

	[Test]
	public async Task A_module_behind_a_policy_refuses_every_operation_to_someone_who_is_not_signed_in()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/locked", new Strongbox { Name = "Loom" }, o => o.Protected = true);

		report.Passed.Should().HaveCount(6).And.OnlyContain(p => p.EndsWith("is refused to someone who is not signed in", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_module_said_to_be_protected_that_is_open_is_caught()
	{
		await using var host = await Start();

		var report = await ModuleConformance.CheckAsync(host, "/sprockets", new Sprocket { Name = "Loom" }, o => o.Protected = true);

		report.Failed.Should().Contain(f => f.StartsWith("POST", StringComparison.Ordinal) && f.Contains("answered 201", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_module_with_an_idempotent_create_is_held_to_it()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/payments", new Payment { Amount = 5 }, o =>
		{
			o.Idempotent = true;
			// the module shows any id: a payment is only ever read by the number it was given
			o.MissingId = "not-a-number";
			// the module shows a payment by its id alone
			_ = o.ServerSet.Add("amount");
		});

		report.Passed.Should().Contain("the same Idempotency-Key makes one item");
	}

	[Test]
	public async Task A_module_that_throws_loses_data_and_ignores_versions_is_caught_on_each_count()
	{
		await using var host = await Start();

		var report = await ModuleConformance.CheckAsync(host, "/broken", new Gadget { Name = "Orrery", Gears = 12 }, o => o.Versioned = true);

		report
			.Failed
			.Should()
			.Contain(
				f => f.StartsWith("no value of 'gears' makes a 5xx", StringComparison.Ordinal) && f.Contains(
					"the server threw InvalidOperationException",
					StringComparison.Ordinal
				)
			);
		report
			.Failed
			.Should()
			.Contain(
				f => f.StartsWith("what is created reads back as it was sent", StringComparison.Ordinal) && f.Contains(
					"'name' was sent as \"Orrery\" and read back as \"Or\"",
					StringComparison.Ordinal
				)
			);
		report.Failed.Should().Contain(f => f.StartsWith("an update with a stale If-Match is a 412", StringComparison.Ordinal));
		report.Passed.Should().Contain("a valid create answers 201 with a Location");
		var thrown = async () => await ModuleConformance.RunAsync(host, "/broken", new Gadget { Name = "Orrery" }, o => o.Versioned = true);
		(await thrown.Should().ThrowAsync<PlumbTestException>()).Which.Message.Should().Contain("/broken does not conform").And.Contain("3 failed");
	}

	[Test]
	public async Task A_server_that_turns_an_exception_into_a_500_is_held_to_it_as_well()
	{
		await using var host = await PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson();
		}, app =>
		{
			app.UseExceptionHandler(handler => handler.Run(context =>
			{
				context.Response.StatusCode = 500;
				return Task.CompletedTask;
			}));
			app.MapModules();
		});

		var report = await ModuleConformance.CheckAsync(host, "/broken", new Gadget { Name = "Orrery", Gears = 12 });

		report
			.Failed
			.Should()
			.Contain(f => f.StartsWith("no value of 'gears' makes a 5xx", StringComparison.Ordinal) && f.Contains("-1 answered 500", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_module_without_a_create_has_what_depends_on_it_skipped_not_failed()
	{
		await using var host = await Start();

		var report = await ModuleConformance.RunAsync(host, "/articles", new Article { Headline = "x" });

		report.Failed.Should().BeEmpty();
		report.Skipped.Should().Contain(s => s.StartsWith("create:", StringComparison.Ordinal));
		report.Passed.Should().Contain("an id nothing has is a 404");
	}

	[Test]
	public async Task Whatever_a_valid_widget_is_it_conforms()
	{
		var names = Gen.Char["abcXYZ 09-_é日"].List[1, 12].Select(c => string.Concat(c).Trim()).Where(t => t.Length > 0);

		await Gen.Select(names, Gen.Int[0, 50]).SampleAsync(
			async t =>
			{
				await using var host = await Start();

				var report = await ModuleConformance.CheckAsync(host, "/widgets", new Widget { Name = t.Item1, Quantity = t.Item2 });

				report.Failed.Should().BeEmpty();
			},
			iter: 8
		);
	}
}
