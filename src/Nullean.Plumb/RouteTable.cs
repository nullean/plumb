using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>
/// In Development, once the app has started, logs one line per route a module mapped: the method, the pattern, the module and who may call it.
/// It is how you see what Plumb mapped, and a quick check that a policy landed where you meant it to.
/// </summary>
internal sealed class RouteTable(
	IServiceProvider services,
	IHostEnvironment? environment,
	IHostApplicationLifetime? lifetime,
	ILoggerFactory logs
) : IHostedService
{
	public Task StartAsync(CancellationToken cancellationToken)
	{
		if (environment?.IsDevelopment() == true && lifetime is not null)
			_ = lifetime.ApplicationStarted.Register(Log);
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	private void Log()
	{
		var log = logs.CreateLogger("Nullean.Plumb");
		if (!log.IsEnabled(LogLevel.Information))
			return;
		var rows = Rows(services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints));
		if (rows.Count == 0)
			return;
		log.LogInformation("{Routes}", Format(rows));
	}

	internal static List<(string Method, string Pattern, string Module, string Access)> Rows(IEnumerable<Endpoint> endpoints) =>
		[
			.. endpoints
				.OfType<RouteEndpoint>()
				.Select(e => (Endpoint: e, Module: e.Metadata.GetMetadata<ModuleEndpoint>()?.Module.Name))
				.Where(e => e.Module is not null)
				.SelectMany(
					e => (e.Endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Where(m => m != "HEAD").Select(
						method => (method, e.Endpoint.RoutePattern.RawText ?? "", e.Module!, Access(e.Endpoint))
					)
				)
				.OrderBy(r => r.Item2, StringComparer.Ordinal)
				.ThenBy(r => r.method, StringComparer.Ordinal)
		];

	private static string Access(Endpoint endpoint)
	{
		if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
			return "anonymous";
		var rules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
		if (rules.Count == 0)
			return "open";
		return string.Join(
			" + ",
			rules.Select(r => r.Policy is { Length: > 0 } p ? $"policy {p}" : r.Roles is { Length: > 0 } roles ? $"roles {roles}" : "signed in")
		);
	}

	internal static string Format(IReadOnlyList<(string Method, string Pattern, string Module, string Access)> rows)
	{
		var method = rows.Max(r => r.Method.Length);
		var pattern = rows.Max(r => r.Pattern.Length);
		var module = rows.Max(r => r.Module.Length);
		var text = new StringBuilder("The routes of the modules (Development only):");
		foreach (var row in rows)
			_ = text
				.Append("\n  ")
				.Append(row.Method.PadRight(method))
				.Append("  ")
				.Append(row.Pattern.PadRight(pattern))
				.Append("  ")
				.Append(row.Module.PadRight(module))
				.Append("  ")
				.Append(row.Access);
		return text.ToString();
	}
}
