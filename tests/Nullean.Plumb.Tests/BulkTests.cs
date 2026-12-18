using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>An item action asked of several rows at once: each done on its own, and what was left said so.</summary>
public sealed class BulkTests
{
	private static async Task<int> Make(Host host, int quantity)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets")
		{
			Content = new StringContent($"{{\"name\":\"w\",\"quantity\":{quantity}}}", Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
	}

	private static async Task<(HttpResponseMessage Response, string Body)> Bulk(Host host, string json)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets/bulk/take")
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		};
		request.Headers.Accept.ParseAdd("application/json");
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task An_id_that_is_not_text_is_a_400_not_a_500()
	{
		await using var host = await Host.Start();

		// a lone surrogate is valid JSON and cannot be read as a string
		var (response, _) = await Bulk(host, "{\"ids\":[\"\\ud800\"]}");

		((int)response.StatusCode).Should().BeInRange(400, 499);
	}

	[Test]
	public async Task Each_id_is_done_and_the_ones_that_are_not_there_are_said()
	{
		await using var host = await Host.Start();
		var a = await Make(host, 5);
		var b = await Make(host, 5);

		var (response, body) = await Bulk(host, $"{{\"ids\":[{a},\"{b}\",99,{a}]}}");

		((int)response.StatusCode).Should().BeInRange(200, 299);
		var summary = System.Text.Json.JsonDocument.Parse(body).RootElement;
		summary.GetProperty("done").GetInt32().Should().Be(2);
		summary.GetProperty("of").GetInt32().Should().Be(3);
		summary.GetProperty("left")[0].GetProperty("reason").GetString().Should().Be("99 is not there.");
		host.Widgets.Find(a)!.Quantity.Should().Be(4);
		host.Widgets.Find(b)!.Quantity.Should().Be(4);
	}

	[Test]
	[Arguments("{}")]
	[Arguments("{\"ids\":[]}")]
	[Arguments("{\"ids\":\"1\"}")]
	[Arguments("[1]")]
	[Arguments("{")]
	public async Task Nothing_chosen_or_a_body_that_is_not_a_list_is_a_400(string json)
	{
		await using var host = await Host.Start();

		var (response, _) = await Bulk(host, json);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task More_than_a_thousand_is_a_400()
	{
		await using var host = await Host.Start();

		var (response, _) = await Bulk(host, $"{{\"ids\":[{string.Join(",", Enumerable.Range(1, 1001))}]}}");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task The_list_page_has_a_checkbox_for_each_row_and_a_button_and_the_form_posts_back_to_the_list()
	{
		await using var host = await Host.Start();
		var a = await Make(host, 5);
		using var page = await host.Send(HttpMethod.Get, "/widgets", "text/html");
		var html = await page.Content.ReadAsStringAsync();

		html
			.Should()
			.Contain($"<input type=\"checkbox\" name=\"id\" value=\"{a}\" form=\"plumb-bulk\"")
			.And
			.Contain("formaction=\"/widgets/bulk/take\"")
			.And
			.Contain("Take selected");
		using var posted = await host.Post("/widgets/bulk/take", "/widgets", ("id", "1"), ("id", a.ToString()));

		posted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Widgets.Find(a)!.Quantity.Should().Be(4);
	}

	[Test]
	public async Task A_form_without_the_token_is_refused_and_nothing_is_done()
	{
		await using var host = await Host.Start();
		var a = await Make(host, 5);
		using var content = new FormUrlEncodedContent([new("id", a.ToString())]);
		using var request = new HttpRequestMessage(HttpMethod.Post, "/widgets/bulk/take") { Content = content };
		request.Headers.Accept.ParseAdd("text/html");

		using var response = await host.Client.SendAsync(request);

		((int)response.StatusCode).Should().BeInRange(400, 499);
		host.Widgets.Find(a)!.Quantity.Should().Be(5);
	}

	[Test]
	public async Task Whatever_is_chosen_exactly_the_existing_ones_are_done_once()
	{
		await using var host = await Host.Start();
		var made = new List<int>();
		for (var i = 0; i < 6; i++)
			made.Add(await Make(host, 50));
		var choice = Gen.Int[2, 13].List[1, 10];
		foreach (var ids in Enumerable.Range(0, 15).Select(_ => choice.Single()))
		{
			var before = made.ToDictionary(id => id, id => host.Widgets.Find(id)!.Quantity);
			var chosen = ids.Distinct().ToList();

			var (_, body) = await Bulk(host, $"{{\"ids\":[{string.Join(",", ids)}]}}");

			var there = chosen.Where(made.Contains).ToList();
			var summary = System.Text.Json.JsonDocument.Parse(body).RootElement;
			summary.GetProperty("done").GetInt32().Should().Be(there.Count);
			summary.GetProperty("of").GetInt32().Should().Be(chosen.Count);
			foreach (var id in made)
				host.Widgets.Find(id)!.Quantity.Should().Be(before[id] - (there.Contains(id) ? 1 : 0));
		}
	}
}
