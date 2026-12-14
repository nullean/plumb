using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class ClientTests
{
	private static System.Text.Json.JsonSerializerOptions Json => TestJson.Default.Options;

	[Test]
	public async Task The_operations_round_trip()
	{
		await using var host = await Host.Start();
		var widgets = new WidgetClient(host.Client, Json);

		var created = await widgets.CreateAsync(new Widget { Name = "Second", Colour = Colour.Green });
		var shown = await widgets.ShowAsync(created.Id);
		var updated = await widgets.UpdateAsync(created.Id, created with { Name = "Renamed" });
		var listed = await widgets.ListAsync();

		shown.Should().Be(created);
		updated!.Name.Should().Be("Renamed");
		listed.Select(w => w.Name).Should().Equal("First", "Renamed");
		(await widgets.ShowAsync(99)).Should().BeNull();
		(await widgets.UpdateAsync(99, created)).Should().BeNull();
	}

	[Test]
	public async Task A_broken_rule_says_which_field()
	{
		await using var host = await Host.Start();

		var refused = (await FluentActions
			.Awaiting(() => new WidgetClient(host.Client, Json).CreateAsync(new Widget()))
			.Should()
			.ThrowAsync<ModuleClientException>()).Which;

		refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		refused.Errors.Should().ContainKey("name");
		refused.Problem!.Title.Should().NotBeNullOrEmpty();
	}

	[Test]
	public async Task A_warning_comes_with_the_value()
	{
		await using var host = await Host.Start();
		var notices = new List<ClientNotice>();
		var widgets = new WidgetClient(host.Client, Json) { OnNotices = notices.AddRange };

		var created = await widgets.CreateAsync(new Widget { Name = "Many", Quantity = 100 });

		created.Name.Should().Be("Many");
		notices.Should().ContainSingle().Which.Message.Should().Be("That is a lot of widgets.");
	}

	[Test]
	public async Task An_action_answers_with_what_its_call_returns()
	{
		await using var host = await Host.Start();
		var widgets = new WidgetClient(host.Client, Json);

		Widget taken = await widgets.TakeAsync(1);
		await widgets.TouchAsync(1);

		taken.Quantity.Should().Be(0);
	}

	[Test]
	public async Task A_query_record_becomes_the_query_string_and_a_page_says_what_comes_next()
	{
		await using var host = await Host.Start();
		var books = new BookClient(host.Client, Json);

		var first = await books.ListAsync(new BookQuery { Q = "a & b", Size = 2, Colour = Colour.Green, Tag = ["x", "y"] });
		var asked = host.Books.Asked!;
		var second = await books.ListAsync(new BookQuery { Cursor = first.Next });

		(asked.Q, asked.Size, asked.Colour).Should().Be(("a & b", 2, Colour.Green));
		asked.Tag.Should().Equal("x", "y");
		first.Items.Select(b => b.Title).Should().Equal("Emma", "Dune");
		second.Items.Select(b => b.Title).Should().Equal("Ulysses");
		second.Next.Should().BeNull();
	}

	[Test]
	public async Task A_stream_yields_items_as_they_arrive()
	{
		await using var host = await Host.Start();
		var readings = new ReadingClient(host.Client, Json);

		await using var items = readings.ListAsync().GetAsyncEnumerator();
		(await items.MoveNextAsync()).Should().BeTrue();
		var first = items.Current.Id;
		host.Books.Release.SetResult();
		(await items.MoveNextAsync()).Should().BeTrue();

		(first, items.Current.Id).Should().Be((1, 2));
	}

	[Test]
	public async Task A_versioned_item_is_changed_by_naming_the_version_read()
	{
		await using var host = await Host.Start();
		var memos = new MemoClient(host.Client, Json);

		var read = (await memos.ShowAsync(1))!;
		var changed = (await memos.UpdateAsync(1, read.Value with { Text = "Changed" }, read.Version))!;
		var stale = (await FluentActions.Awaiting(() => memos.DeleteAsync(1, read.Version)).Should().ThrowAsync<ModuleClientException>()).Which;
		var deleted = await memos.DeleteAsync(1, changed.Version);

		changed.Value.Text.Should().Be("Changed");
		stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
		deleted.Should().BeTrue();
	}

	[Test]
	public async Task A_child_takes_its_parent_and_a_host_prefix_comes_from_the_base_address()
	{
		await using var host = await Host.Start(prefix: "/api");
		host.Client.BaseAddress = new Uri("http://localhost/api");
		var lines = new BasketLineClient(host.Client, Json);

		var listed = await lines.ListAsync(7);
		var created = await lines.CreateAsync(7, new BasketLine { Sku = "fig" });
		var shown = await lines.ShowAsync(created.Id);
		await lines.EmptyAsync(8);

		listed.Select(l => l.Sku).Should().Equal("apple");
		created.Id.Should().Be(new LineKey(7, 2));
		shown.Should().Be(created);
		host.Baskets.In(8).Should().BeEmpty();
	}

	[Test]
	public async Task A_state_machines_actions_and_an_idempotency_key_are_methods()
	{
		await using var host = await Host.Start();
		var tickets = new TicketClient(host.Client, Json);
		var payments = new PaymentClient(host.Client, Json);

		await tickets.SubmitAsync(1);
		var back = await tickets.SendBackAsync(1, new Comment { Text = "Again" });
		var one = await payments.CreateAsync(new Payment { Amount = 10 }, idempotencyKey: "k1");
		var again = await payments.CreateAsync(new Payment { Amount = 10 }, idempotencyKey: "k1");

		back.Note.Should().Be("Again");
		again.Should().Be(one);
		host.Payments.Created.Should().Be(1);
	}

	[Test]
	public async Task Files_go_up_and_come_down_and_events_arrive()
	{
		await using var host = await Host.Start();
		var assets = new AssetClient(host.Client, Json);

		await assets.RawAsync(1, new StringContent("bytes", System.Text.Encoding.UTF8, "application/octet-stream"));
		using var file = (await assets.ContentAsync(1))!;
		var content = await new StreamReader(file.Content).ReadToEndAsync();
		var events = new List<string>();
		await foreach (var asset in assets.EventsAsync())
			events.Add(asset.Name);

		host.Assets.Received.Should().Equal(("raw", "bytes"));
		(content, file.FileName).Should().Be(("0123456789", "ten.txt"));
		events.Should().Equal("<b>", "two");
		(await assets.ContentAsync(2)).Should().BeNull();
	}
}
