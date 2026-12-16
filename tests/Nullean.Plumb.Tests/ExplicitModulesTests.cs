using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb.Tests;

/// <summary>A host that lists its modules exposes those and no others, and is told when the list is wrong or nothing is mapped.</summary>
public class ExplicitModulesTests
{
	private sealed class Capture : ILoggerProvider, ILogger
	{
		public List<string> Lines { get; } = [];

		public ILogger CreateLogger(string categoryName) => this;

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Add($"{logLevel}: {formatter(state, exception)}");

		public void Dispose()
		{ }
	}

	private static async Task<WebApplication> Start(Action<IServiceCollection> add, bool map = true, Capture? log = null)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddLogging(l => l.ClearProviders());
		if (log is not null)
			builder.Services.AddLogging(l => l.AddProvider(log));
		Host.Services(builder);
		add(builder.Services);
		var app = builder.Build();
		if (map)
			_ = app.MapModules();
		await app.StartAsync();
		return app;
	}

	[Test]
	public async Task Only_the_listed_modules_have_routes()
	{
		await using var app = await Start(s => s.AddModules(m => m.Add<WidgetsModule>()).AddJson());
		var client = app.GetTestClient();

		(await client.GetAsync("/widgets")).StatusCode.Should().Be(HttpStatusCode.OK);
		(await client.GetAsync("/accounts")).StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Without_a_list_every_module_has_routes()
	{
		await using var app = await Start(s => s.AddModules().AddJson());
		var client = app.GetTestClient();

		(await client.GetAsync("/widgets")).StatusCode.Should().Be(HttpStatusCode.OK);
		(await client.GetAsync("/accounts")).StatusCode.Should().NotBe(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_type_that_is_not_a_module_stops_the_app_at_mapping()
	{
		var start = () => Start(s => s.AddModules(m => m.Add<ExplicitModulesTests>()).AddJson());

		(await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*ExplicitModulesTests*not a module*");
	}

	[Test]
	public async Task Registering_modules_and_never_mapping_them_is_warned_about()
	{
		var log = new Capture();
		await using var app = await Start(s => s.AddModules().AddJson(), map: false, log);

		log.Lines.Should().Contain(l => l.StartsWith("Warning", StringComparison.Ordinal) && l.Contains("MapModules()", StringComparison.Ordinal));
	}

	[Test]
	public async Task Mapping_them_is_not_warned_about()
	{
		var log = new Capture();
		await using var app = await Start(s => s.AddModules().AddJson(), log: log);

		log.Lines.Should().NotContain(l => l.Contains("MapModules()", StringComparison.Ordinal));
	}

	[Test]
	public async Task A_module_attribute_and_an_irregular_plural_set_the_route()
	{
		await using var app = await Start(s => s.AddModules().AddJson());
		var client = app.GetTestClient();

		(await client.GetAsync("/contraptions/1")).StatusCode.Should().Be(HttpStatusCode.OK);
		(await client.GetAsync("/gizmos/1")).StatusCode.Should().Be(HttpStatusCode.NotFound);
		(await client.GetAsync("/people/1")).StatusCode.Should().Be(HttpStatusCode.OK);
	}
}
