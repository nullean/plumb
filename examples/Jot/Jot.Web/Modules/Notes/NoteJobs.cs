using Jot.Services;
using Nullean.Plumb;

namespace Jot.Web.Modules.Notes;

/// <summary>Work on notes that no request starts: a module with no entity, whose service is the one the notes module calls.</summary>
public sealed class NoteJobs : Module<NoteService>
{
	protected override void Configure(ModuleBuilder<NoteService> f) =>
		// every night at 03:00 UTC; a night the app was not running is not made up, and a run that is still going is not started over
		f
			.Schedule("purge-archived", CronExpression.Daily(hour: 3))
			.Use(notes => notes.RemoveArchived())
			.Retry(3, Backoff.Exponential(TimeSpan.FromSeconds(30)))
			.Timeout(TimeSpan.FromMinutes(5));
}
