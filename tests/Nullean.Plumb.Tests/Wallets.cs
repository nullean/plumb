#if NET11_0_OR_GREATER
using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public sealed record Card
{
	public string Number { get; init; } = "";
}

public sealed record Cash;

public union Means(Card, Cash);

public sealed record Wallet
{
	public int Id { get; init; }
	public IReadOnlyList<Means> Means { get; init; } = [];
}

public sealed class WalletStore
{
	public Wallet Stored { get; set; } = new() { Id = 1, Means = [new Means(new Card { Number = "4111" })] };

	public Wallet Save(Wallet wallet) => Stored = wallet;
}

public sealed class WalletsModule : Module<Wallet, int, WalletStore>
{
	protected override void Configure(ModuleBuilder<Wallet, int, WalletStore> f)
	{
		f.Show.Use((s, _) => s.Stored);
		f.Update.Use((s, _, wallet) => s.Save(wallet));
	}
}

public class UnionFormTests
{
	[Test]
	public async Task A_list_of_a_union_edits_each_case_and_adds_one_with_nothing_to_fill_in()
	{
		await using var host = await Host.Start();
		using var page = await host.Send(HttpMethod.Get, "/wallets/1/edit", "text/html");
		var form = await page.Content.ReadAsStringAsync();

		using var saved = await host.Post(
			"/wallets/1",
			"/wallets/1/edit",
			("Means.Index", ""),
			("Means.Index", "0"),
			("Means[0]._kind", "Card"),
			("Means[0]._type", "Card"),
			("Means[0].Number", "4222"),
			("Means.Index", "n1"),
			("Means[n1]._kind", "Cash"),
			("Means[n1]._type", "Cash")
		);

		form.Should().Contain("name=\"Means[0].Number\"").And.Contain("value=\"add:Means:Cash\"");
		saved.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Wallets.Stored.Means.Select(m => m.Value).Should().Equal(new Card { Number = "4222" }, new Cash());
	}
}
#endif
