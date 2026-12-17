using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb.Tests;

/// <summary>In Development the app says what its modules mapped, and who may call each route.</summary>
public sealed class RouteTableTests
{
	private sealed class Capture : ILoggerProvider, ILogger
	{
		public List<string> Lines { get; } = [];

		public ILogger CreateLogger(string categoryName) =>
			categoryName == "Nullean.Plumb" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Add(formatter(state, exception));

		public void Dispose()
		{ }
	}

	private static async Task<List<string>> Start(string environment)
	{
		var capture = new Capture();
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		builder.WebHost.UseTestServer();
		builder.Logging.AddProvider(capture);
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapModules();
		await app.StartAsync();
		await app.DisposeAsync();
		return capture.Lines;
	}

	[Test]
	public async Task Development_lists_every_route_with_its_module_and_its_access()
	{
		var lines = await Start("Development");

		var table = lines.Single(l => l.StartsWith("The routes of the modules", StringComparison.Ordinal));
		table.Should().MatchRegex(@"GET\s+/widgets/\s+WidgetsModule\s+open");
		table.Should().MatchRegex(@"GET\s+/widgets/\{id\}\s+WidgetsModule");
		table.Should().NotContain("HEAD");
		table.Should().MatchRegex(@"POST\s+/memos/\{id\}/purge\s+MemosModule\s+signed in");
	}

	[Test]
	public async Task Production_says_nothing()
	{
		var lines = await Start("Production");

		lines.Should().NotContain(l => l.StartsWith("The routes of the modules", StringComparison.Ordinal));
	}
}
