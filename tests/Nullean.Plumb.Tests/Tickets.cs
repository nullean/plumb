namespace Nullean.Plumb.Tests;

public enum TicketStatus
{
	Draft,
	InReview,
	Published
}

public enum TicketTrigger
{
	Submit,
	SendBack,
	Publish
}

public sealed record Ticket
{
	public int Id { get; init; }
	public TicketStatus Status { get; init; }
	public bool Frozen { get; init; }
	public string Note { get; init; } = "";
}

public sealed record Comment
{
	public string Text { get; init; } = "";
}

public sealed class TicketStore
{
	public static readonly StateMachine<TicketStatus, TicketTrigger> Lifecycle = StateMachine
		.Define<TicketStatus, TicketTrigger>(TicketStatus.Draft)
		.Permit(TicketTrigger.Submit, TicketStatus.Draft, TicketStatus.InReview)
		.Permit(TicketTrigger.SendBack, TicketStatus.InReview, TicketStatus.Draft)
		.Permit(TicketTrigger.Publish, TicketStatus.InReview, TicketStatus.Published)
		.Build();

	public Ticket Stored { get; set; } = new() { Id = 1 };

	public Ticket Move(TicketTrigger trigger, string note = "") => Stored = Stored with { Status = Lifecycle.Fire(Stored.Status, trigger), Note = note };
}

[GenerateClient]
public sealed class TicketsModule : Module<Ticket, int, TicketStore>
{
	protected override void Configure(ModuleBuilder<Ticket, int, TicketStore> f)
	{
		f.Show.Use((s, id) => id == 1 ? s.Stored : null);

		var lifecycle = f.Machine(TicketStore.Lifecycle, ticket => ticket.Status);
		lifecycle.Action(TicketTrigger.Submit).Use((s, _) => s.Move(TicketTrigger.Submit));
		lifecycle.Action<Comment>(TicketTrigger.SendBack).Use((s, _, comment) => s.Move(TicketTrigger.SendBack, comment.Text));
		// the machine permits it, this says more
		lifecycle.Action(TicketTrigger.Publish).When(ticket => !ticket.Frozen).Use((s, _) => s.Move(TicketTrigger.Publish));
	}
}
