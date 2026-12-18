using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

public static class CspReportExtensions
{
	private const long Limit = 64 * 1024;

	/// <summary>
	/// Receives Content Security Policy violation reports (<c>/_plumb/csp</c> unless said otherwise): the older <c>report-uri</c> body
	/// (<c>application/csp-report</c>) and the <c>Reporting-Endpoints</c> one (<c>application/reports+json</c>). Each violation is logged as a
	/// warning and counted by <c>plumb.csp.violations</c> (tagged with the directive), and the answer is 204. Anything that is not a report is a 400.
	/// Point a policy at it with <c>report-uri /_plumb/csp</c>, or <c>report-to csp</c> and <c>Reporting-Endpoints: csp="/_plumb/csp"</c>. Anyone can
	/// post to it, so it keeps nothing of what it is sent but a short, cleaned directive name and, in the log, a shortened address.
	/// </summary>
	public static IEndpointConventionBuilder MapCspReports(this IEndpointRouteBuilder app, string pattern = "/_plumb/csp") =>
		app
			.MapMethods(pattern, [HttpMethods.Post], async context =>
			{
				var type = context.Request.ContentType?.Split(';')[0].Trim();
				if (type is not ("application/csp-report" or "application/reports+json" or "application/json") || context.Request.ContentLength > Limit)
				{
					context.Response.StatusCode = StatusCodes.Status400BadRequest;
					return;
				}
				List<(string Directive, string Blocked)> found;
				try
				{
					using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
					found = Read(body.RootElement);
				}
				// an InvalidOperationException is a string that is not text (a lone surrogate): valid JSON that cannot be read as a string
				catch (Exception e) when (e is JsonException or InvalidOperationException)
				{
					context.Response.StatusCode = StatusCodes.Status400BadRequest;
					return;
				}
				if (found.Count == 0)
				{
					context.Response.StatusCode = StatusCodes.Status400BadRequest;
					return;
				}
				var log = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Nullean.Plumb");
				foreach (var (directive, blocked) in found)
				{
					Violations.Add(1, new KeyValuePair<string, object?>("directive", directive));
					if (log.IsEnabled(LogLevel.Warning))
						log.LogWarning("CSP violation: {Directive} blocked {Blocked}", directive, blocked);
				}
				context.Response.StatusCode = StatusCodes.Status204NoContent;
			})
			.ExcludeFromDescription()
			.DisableAntiforgery();

	private static readonly Meter Meter = new("Nullean.Plumb");
	private static readonly Counter<long> Violations = Meter.CreateCounter<long>(
		"plumb.csp.violations",
		"{violation}",
		"Content Security Policy violations that browsers reported."
	);

	internal static List<(string Directive, string Blocked)> Read(JsonElement root)
	{
		var found = new List<(string, string)>();
		if (root.ValueKind == JsonValueKind.Array)
		{
			foreach (var report in root.EnumerateArray().Take(20))
			{
				if (report.ValueKind == JsonValueKind.Object && report.TryGetProperty("body", out var body))
					Add(found, body);
			}
		}
		else if (root.ValueKind == JsonValueKind.Object)
			Add(found, root.TryGetProperty("csp-report", out var legacy) ? legacy : root);
		return found;
	}

	private static void Add(List<(string, string)> found, JsonElement body)
	{
		if (body.ValueKind != JsonValueKind.Object)
			return;
		var directive = Text(body, "effectiveDirective") ?? Text(body, "effective-directive") ?? Text(body, "violated-directive") ?? Text(
			body,
			"violatedDirective"
		);
		if (directive is null)
			return;
		var blocked = Text(body, "blockedURL") ?? Text(body, "blocked-uri") ?? "";
		found.Add((Clean(directive), Cut(blocked)));
	}

	private static string? Text(JsonElement body, string name) =>
		body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	// a directive is a short lowercase name; anything else is one bucket, so the metric cannot be filled with what a stranger sends
	internal static string Clean(string directive)
	{
		var name = directive.Split(' ')[0].ToLowerInvariant();
		return name.Length is > 0 and <= 40 && name.All(c => c is (>= 'a' and <= 'z') or '-') ? name : "other";
	}

	internal static string Cut(string value) => new([.. value.Where(c => c >= ' ').Take(200)]);
}
