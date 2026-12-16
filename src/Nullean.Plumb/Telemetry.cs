using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>
/// What Plumb tells an observer about the operations of its modules: a span and two metrics per operation, and a log line for a refusal worth
/// seeing. The source and the meter are both called <see cref="Name"/>. Tags are names from code (module, entity, operation) and an outcome,
/// never an id, a path or anything a user sent.
/// </summary>
internal static partial class Telemetry
{
	public const string Name = "Nullean.Plumb";

	public const string ModuleTag = "plumb.module";
	public const string EntityTag = "plumb.entity";
	public const string OperationTag = "plumb.operation";
	public const string OutcomeTag = "plumb.outcome";

	private static readonly string? Version = typeof(Telemetry).Assembly.GetName().Version?.ToString();
	private static readonly ActivitySource Source = new(Name, Version);
	private static readonly Meter Meter = new(Name, Version);
	private static readonly Counter<long> Operations = Meter.CreateCounter<long>("plumb.operations", "{operation}", "Operations of a module that finished.");
	private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
		"plumb.operation.duration",
		"s",
		"How long an operation of a module took."
	);

	/// <summary>The module's class name without <c>Module</c>, in lower case: <c>PaymentsModule</c> is <c>payments</c>.</summary>
	public static string ModuleName(Type module) =>
		(module.Name.EndsWith("Module", StringComparison.Ordinal) && module.Name.Length > "Module".Length
			? module.Name[..^"Module".Length]
			: module.Name).ToLowerInvariant();

	/// <summary>Observes <paramref name="next"/>: nothing but the call when no one listens.</summary>
	public static RequestDelegate Observe(RequestDelegate next, string module, string entity, string operation, ILogger logger)
	{
		var span = $"plumb.{module}.{operation}";
		return context => Source.HasListeners() || Operations.Enabled || Duration.Enabled || logger.IsEnabled(LogLevel.Information)
			? Run(context, next, span, module, entity, operation, logger)
			: next(context);
	}

	private static async Task Run(HttpContext context, RequestDelegate next, string span, string module, string entity, string operation, ILogger logger)
	{
		var started = Stopwatch.GetTimestamp();
		var activity = Source.HasListeners() ? Source.StartActivity(span) : null;
		var status = StatusCodes.Status500InternalServerError;
		try
		{
			await next(context).ConfigureAwait(false);
			status = context.Response.StatusCode;
		}
		catch (Exception e)
		{
			// the type only: a message can carry what the user sent
			_ = activity?.SetTag("error.type", e.GetType().FullName);
			throw;
		}
		finally
		{
			var outcome = Outcome(status);
			var tags = new TagList { { ModuleTag, module }, { EntityTag, entity }, { OperationTag, operation }, { OutcomeTag, outcome } };
			Operations.Add(1, tags);
			Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
			if (activity is not null)
			{
				if (activity.IsAllDataRequested)
				{
					_ = activity.SetTag(ModuleTag, module).SetTag(EntityTag, entity).SetTag(OperationTag, operation).SetTag(OutcomeTag, outcome);
					_ = activity.SetTag("http.response.status_code", status);
					if (outcome == Error)
						_ = activity.SetStatus(ActivityStatusCode.Error);
				}
				activity.Dispose();
			}
			Say(logger, context, module, operation, status);
		}
	}

	private const string Error = "error";

	// few and fixed: an outcome is a metric tag
	internal static string Outcome(int status) => status switch
	{
		< 400 => "ok",
		StatusCodes.Status404NotFound => "not_found",
		StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => "denied",
		StatusCodes.Status409Conflict or StatusCodes.Status412PreconditionFailed or StatusCodes.Status428PreconditionRequired => "conflict",
		< 500 => "invalid",
		_ => Error
	};

	private static void Say(ILogger logger, HttpContext context, string module, string operation, int status)
	{
		if (context.Response.Headers.ContainsKey("Idempotency-Replayed"))
			Replayed(logger, module, operation);
		else if (operation.EndsWith(".validate", StringComparison.Ordinal))
		{
			if (status >= StatusCodes.Status400BadRequest)
				ValidateRefused(logger, module, operation, status);
		}
		else if (status == StatusCodes.Status409Conflict)
			Conflicted(logger, module, operation);
		else if (status == StatusCodes.Status422UnprocessableEntity)
			Unprocessable(logger, module, operation);
		else if (status is StatusCodes.Status412PreconditionFailed or StatusCodes.Status428PreconditionRequired)
			PreconditionRefused(logger, module, operation, status);
	}

	[LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Module} {Operation} refused with 409: a conflict.")]
	private static partial void Conflicted(ILogger logger, string module, string operation);

	[LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "{Module} {Operation} refused with 422: an Idempotency-Key was used for another request.")]
	private static partial void Unprocessable(ILogger logger, string module, string operation);

	[LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "{Module} {Operation} answered again from an Idempotency-Key.")]
	private static partial void Replayed(ILogger logger, string module, string operation);

	[LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "{Module} {Operation} refused with {Status}: the version sent is missing or stale.")]
	private static partial void PreconditionRefused(ILogger logger, string module, string operation, int status);

	[LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "{Module} {Operation} would be refused with {Status}.")]
	private static partial void ValidateRefused(ILogger logger, string module, string operation, int status);
}
