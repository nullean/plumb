using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

// what Plumb tells an observer of the jobs of its modules: a span and two metrics per attempt, and a log line for what an operator acts on.
// Tags are names from code (module, job) and an outcome from a short fixed list; never a run id, an input or a message.
internal static partial class Telemetry
{
	public const string JobTag = "plumb.job";
	public const string AttemptTag = "plumb.attempt";

	private static readonly Counter<long> JobAttempts = Meter.CreateCounter<long>("plumb.jobs", "{attempt}", "Attempts of jobs that ended.");
	private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>("plumb.job.duration", "s", "How long an attempt of a job took.");

	/// <summary>The class name of a module without a trailing <c>Module</c>: <c>NotesModule</c> is <c>Notes</c>, <c>NoteJobs</c> stays.</summary>
	public static string ModuleClassName(Type module) =>
		module.Name.EndsWith("Module", StringComparison.Ordinal) && module.Name.Length > "Module".Length ? module.Name[..^"Module".Length] : module.Name;

	public static Activity? JobStarted(string module, string job, int attempt)
	{
		if (!Source.HasListeners())
			return null;
		var activity = Source.StartActivity($"plumb.{module.ToLowerInvariant()}.job.{job}");
		if (activity is { IsAllDataRequested: true })
			_ = activity.SetTag(ModuleTag, module).SetTag(JobTag, job).SetTag(AttemptTag, attempt);
		return activity;
	}

	public static void JobEnded(Activity? activity, string module, string job, string outcome, TimeSpan took)
	{
		var tags = new TagList { { ModuleTag, module }, { JobTag, job }, { OutcomeTag, outcome } };
		JobAttempts.Add(1, tags);
		JobDuration.Record(took.TotalSeconds, tags);
		if (activity is null)
			return;
		if (activity.IsAllDataRequested)
		{
			_ = activity.SetTag(OutcomeTag, outcome);
			if (outcome is "failed" or "timeout" or "retry")
				_ = activity.SetStatus(ActivityStatusCode.Error);
		}
		activity.Dispose();
	}

	[LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "The job engine failed and will try again.")]
	public static partial void EngineFailed(ILogger logger, Exception error);

	[LoggerMessage(EventId = 11, Level = LogLevel.Debug, Message = "Removed {Count} finished job runs past their retention.")]
	public static partial void Swept(ILogger logger, int count);

	[LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "{Module}/{Job} was not started for one of its times: it was started for it already, or its last run is still going.")]
	public static partial void FireSkipped(ILogger logger, string module, string job);

	[LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "A run of {Module}/{Job} is no longer held by this instance, so what it did is not recorded.")]
	public static partial void Lost(ILogger logger, string module, string job);

	[LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "{Module}/{Job} failed for good on attempt {Attempt}.")]
	public static partial void Failed(ILogger logger, string module, string job, int attempt, Exception error);

	[LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "{Module}/{Job} failed on attempt {Attempt}; it is tried again in {Wait}.")]
	public static partial void Retrying(ILogger logger, string module, string job, int attempt, TimeSpan wait, Exception? error);

	[LoggerMessage(EventId = 16, Level = LogLevel.Error, Message = "{Module}/{Job} failed on attempt {Attempt}, its last.")]
	public static partial void GaveUp(ILogger logger, string module, string job, int attempt, Exception? error);
}
