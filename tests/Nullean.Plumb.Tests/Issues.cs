namespace Nullean.Plumb.Tests;

public sealed record Issue
{
	public int Id { get; init; }

	public string Title { get; init; } = "";

	public bool Closed { get; init; }
}

public sealed class IssueStore
{
	public IReadOnlyList<Issue> All { get; } = [new Issue { Id = 1, Title = "Open one" }, new Issue { Id = 2, Title = "Shut one", Closed = true }];
}

/// <summary>A list whose rows allow different things: an open issue can be edited, closed and deleted, a closed one only deleted.</summary>
public sealed class IssuesModule : Module<Issue, int, IssueStore>
{
	protected override void Configure(ModuleBuilder<Issue, int, IssueStore> f)
	{
		f.List.Use(s => s.All);
		f.Show.Use((s, id) => s.All.FirstOrDefault(t => t.Id == id));
		f.Update.When(t => !t.Closed).Use((_, _, issue) => issue);
		f
			.Action("close")
			.When(t => !t.Closed)
			.Use((_, _) =>
			{ });
		f.Delete.Use((_, _) => true);
	}
}
