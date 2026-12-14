using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class MachineTests
{
	[Test]
	public async Task A_permitted_trigger_is_an_action_named_after_it()
	{
		await using var host = await Host.Start();

		using var submit = await host.Send(HttpMethod.Post, "/tickets/1/submit", body: "{}");
		using var back = await host.Send(HttpMethod.Post, "/tickets/1/send-back", body: """{"text":"Again"}""");

		(submit.StatusCode, back.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
		(host.Tickets.Stored.Status, host.Tickets.Stored.Note).Should().Be((TicketStatus.Draft, "Again"));
	}

	[Test]
	public async Task A_trigger_the_machine_does_not_permit_is_a_409()
	{
		await using var host = await Host.Start();

		using var publish = await host.Send(HttpMethod.Post, "/tickets/1/publish", body: "{}");
		using var back = await host.Send(HttpMethod.Post, "/tickets/1/send-back", body: """{"text":"Again"}""");

		(publish.StatusCode, back.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Conflict));
		host.Tickets.Stored.Status.Should().Be(TicketStatus.Draft);
	}

	[Test]
	public async Task When_narrows_what_the_machine_permits_rather_than_replacing_it()
	{
		await using var host = await Host.Start();
		host.Tickets.Stored = host.Tickets.Stored with { Status = TicketStatus.InReview, Frozen = true };

		using var frozen = await host.Send(HttpMethod.Post, "/tickets/1/publish", body: "{}");
		host.Tickets.Stored = host.Tickets.Stored with { Status = TicketStatus.Draft, Frozen = false };
		using var draft = await host.Send(HttpMethod.Post, "/tickets/1/publish", body: "{}");

		(frozen.StatusCode, draft.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Conflict));
	}

	[Test]
	public async Task The_page_offers_the_moves_the_machine_permits()
	{
		await using var host = await Host.Start();

		var draft = await Page(host);
		host.Tickets.Stored = host.Tickets.Stored with { Status = TicketStatus.InReview };
		var review = await Page(host);

		draft.Should().Contain("/tickets/1/submit").And.NotContain("/tickets/1/publish");
		review.Should().Contain("/tickets/1/publish").And.NotContain("/tickets/1/submit");
	}

	private static async Task<string> Page(Host host)
	{
		using var response = await host.Send(HttpMethod.Get, "/tickets/1", "text/html");
		return await response.Content.ReadAsStringAsync();
	}
}
