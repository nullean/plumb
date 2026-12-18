using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

[NotInParallel("personal-data")]
public sealed class PersonalDataTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Call(Host host, HttpMethod method, string path, string? user)
	{
		using var request = new HttpRequestMessage(method, path);
		if (user is not null)
			request.Headers.Add("X-User", user);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task The_export_is_everything_the_caller_owns_in_every_module_and_nothing_of_anyone_else()
	{
		await using var host = await Host.Start();

		var (response, body) = await Call(host, HttpMethod.Get, "/me/data", "ada");
		using var json = JsonDocument.Parse(body);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.CacheControl!.NoStore.Should().BeTrue();
		response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
		json.RootElement.GetProperty("EntriesModule").EnumerateArray().Select(e => e.GetProperty("text").GetString()).Should().Equal("mine", "also mine");
		json.RootElement.GetProperty("BillsModule").EnumerateArray().Select(e => e.GetProperty("payer").GetString()).Should().Equal("Ada Lovelace");
		body.Should().NotContain("hers").And.NotContain("Grace");
	}

	[Test]
	public async Task Erasing_deletes_what_can_go_anonymises_what_must_stay_and_reports_it()
	{
		await using var host = await Host.Start();
		var kinds = new System.Collections.Concurrent.ConcurrentQueue<(string, ChangeKind)>();
		using var entries = host
			.Changes
			.For<Entry>()
			.Subscribe(c =>
			{
				kinds.Enqueue(("entry", c.Kind));
				return ValueTask.CompletedTask;
			});
		using var bills = host
			.Changes
			.For<Bill>()
			.Subscribe(c =>
			{
				kinds.Enqueue(("bill", c.Kind));
				return ValueTask.CompletedTask;
			});

		var (response, body) = await Call(host, HttpMethod.Delete, "/me", "ada");
		using var json = JsonDocument.Parse(body);
		await Task.Delay(300);

		kinds.Should().BeEquivalentTo([("entry", ChangeKind.Deleted), ("entry", ChangeKind.Deleted), ("bill", ChangeKind.Updated)]);
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		json.RootElement.GetProperty("EntriesModule").GetProperty("deleted").GetInt32().Should().Be(2);
		json.RootElement.GetProperty("BillsModule").GetProperty("anonymised").GetInt32().Should().Be(1);
		json.RootElement.GetProperty("BillsModule").GetProperty("failed").GetArrayLength().Should().Be(0);
		host.Personal.Entries.Select(e => e.Owner).Should().Equal("grace");
		host.Personal.Bills.Select(b => (b.Owner, b.Payer, b.Amount)).Should().Equal(("ada", "erased", 10m), ("grace", "Grace Hopper", 20m));
		var again = await Call(host, HttpMethod.Delete, "/me", "ada");
		again.Body.Should().Contain("\"deleted\":0");
	}

	[Test]
	public async Task An_anonymised_value_that_breaks_a_rule_stays_and_is_named()
	{
		await using var host = await Host.Start();
		var before = BillsModule.Anonymise;
		BillsModule.Anonymise = b => b with { Payer = "" };
		try
		{
			var (_, body) = await Call(host, HttpMethod.Delete, "/me", "ada");

			body.Should().Contain("1: A bill names who pays.");
			host.Personal.Bills[0].Payer.Should().Be("Ada Lovelace");
		}
		finally
		{
			BillsModule.Anonymise = before;
		}
	}

	[Test]
	public async Task Nobody_signed_in_gets_neither()
	{
		await using var host = await Host.Start();

		var (export, _) = await Call(host, HttpMethod.Get, "/me/data", null);
		var (erase, _) = await Call(host, HttpMethod.Delete, "/me", null);

		export.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		erase.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		host.Personal.Entries.Should().HaveCount(3);
	}

	[Test]
	public async Task Whoever_asks_only_their_own_rows_are_exported_and_erased_and_the_rest_are_untouched()
	{
		var names = Gen.OneOf("ada", "grace", "linus", "nobody");

		await names.SampleAsync(
			async name =>
			{
				await using var host = await Host.Start();
				var others = host.Personal.Entries.Where(e => e.Owner != name).Select(e => e.Id).ToArray();
				var mine = host.Personal.Entries.Count(e => e.Owner == name);

				var (_, exported) = await Call(host, HttpMethod.Get, "/me/data", name);
				var (_, erased) = await Call(host, HttpMethod.Delete, "/me", name);

				JsonDocument.Parse(exported).RootElement.GetProperty("EntriesModule").GetArrayLength().Should().Be(mine);
				JsonDocument.Parse(erased).RootElement.GetProperty("EntriesModule").GetProperty("deleted").GetInt32().Should().Be(mine);
				host.Personal.Entries.Select(e => e.Id).Should().Equal(others);
			},
			iter: 12
		);
	}
}
