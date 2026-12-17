using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Testing;

public sealed partial class PlumbHost
{
	/// <summary>
	/// Starts and follows the jobs of the app: what an action or a service of it would inject. Start a job with the typed key of its module
	/// (<c>host.Jobs.Start(NoteJobsKeys.Export, request)</c>).
	/// </summary>
	public IJobs Jobs => Services.GetRequiredService<IJobs>();

	/// <summary>
	/// Fires the schedules that are due and runs every job that may start, then waits until they have ended, and returns how many attempts it made.
	/// Nothing runs between calls, so a test says when: start a job, call this, then look at its run. The app should say <c>AddJobs(o =&gt; o.Run = false)</c>,
	/// so that no worker races the test; to move time, replace <see cref="TimeProvider"/> with a <c>FakeTimeProvider</c> and advance it before calling this.
	/// Only for the built-in engine.
	/// </summary>
	public Task<int> RunJobsAsync(CancellationToken cancellation = default) => Services.GetRequiredService<InProcessJobEngine>().RunDue(cancellation);
}
