using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

[Constraints]
public sealed partial record Draft
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A draft needs a title.")]
	public string Title { get; init; } = "";

	public int Revision { get; init; }

	public bool Locked { get; init; }

	public static readonly ConstraintSet<Draft> Rules = Constraints<Draft>.Define.Monotonic(
		d => d.Revision,
		MonotonicDirection.NonDecreasing,
		"A revision never goes back."
	);
}

[Constraints]
public sealed partial record Retitle
{
	[Required(ErrorMessage = "A draft needs a title.")]
	public string Title { get; init; } = "";
}

public sealed class DraftStore
{
	public Draft Stored { get; set; } = new() { Id = 1, Title = "First", Revision = 2 };

	/// <summary>Every write a call made, which a validate route makes none of.</summary>
	public int Writes { get; private set; }

	public bool Remove(int id)
	{
		Writes++;
		return id == Stored.Id;
	}

	public Draft Save(Draft draft)
	{
		Writes++;
		return Stored = draft;
	}
}

public sealed class DraftsModule : Module<Draft, int, DraftStore>
{
	protected override void Configure(ModuleBuilder<Draft, int, DraftStore> f)
	{
		f.Show.Use((drafts, id) => id == drafts.Stored.Id ? drafts.Stored : null);
		// only for someone signed in, which holds for asking as much as for doing
		f.Create.Use((drafts, draft) => drafts.Save(draft with { Id = 2 })).Endpoint(e => e.RequireAuthorization());
		f.Update.When(draft => !draft.Locked).Use((drafts, _, draft) => drafts.Save(draft));
		f.Delete.Use((drafts, id) => drafts.Remove(id));
		f.Action("lock").When(draft => !draft.Locked).Use((drafts, _) => drafts.Save(drafts.Stored with { Locked = true }));
		f.Action<Retitle>("retitle").Use((drafts, _, input) => drafts.Save(drafts.Stored with { Title = input.Title }));
	}
}
