namespace Nullean.Plumb.Tests;

/// <summary>A type whose form edits dates that carry an offset.</summary>
public sealed record Meeting
{
	public int Id { get; init; }
	public DateTimeOffset At { get; init; }
	public DateTimeOffset? Ends { get; init; }
}

public sealed class MeetingStore
{
	public Meeting Stored { get; set; } = new() { Id = 1, At = new(2026, 12, 14, 10, 30, 0, TimeSpan.FromHours(2)) };
}

public sealed class MeetingsModule : Module<Meeting, int, MeetingStore>
{
	protected override void Configure(ModuleBuilder<Meeting, int, MeetingStore> f)
	{
		f.Show.Use((meetings, id) => id == meetings.Stored.Id ? meetings.Stored : null);
		f.Update.Use((meetings, _, meeting) => meetings.Stored = meeting);
	}
}
