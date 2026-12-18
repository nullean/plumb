using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary><c>QUERY /pebbles</c>: the list's query record as a JSON body, answered as <c>GET</c> answers the same record in an address.</summary>
public sealed class QueryMethodTests
{
	private static readonly HttpMethod Query = new("QUERY");

	private static async Task<(HttpResponseMessage Response, string Body)> Ask(
		Host host,
		string json,
		string? type = "application/json",
		string path = "/pebbles"
	)
	{
		using var request = new HttpRequestMessage(Query, path) { Content = new StringContent(json, Encoding.UTF8) };
		request.Content.Headers.ContentType = type is null ? null : new(type);
		request.Headers.Accept.ParseAdd("application/json");
		var response = await host.Client.SendAsync(request);
		return (response, Plain(await response.Content.ReadAsStringAsync()));
	}

	private static async Task<string> Get(Host host, string path)
	{
		using var response = await host.Send(HttpMethod.Get, path);
		return Plain(await response.Content.ReadAsStringAsync());
	}

	// a problem carries the id of its request, which is never the same twice
	private static string Plain(string body) => System.Text.RegularExpressions.Regex.Replace(body, ",\"traceId\":\"[^\"]*\"", "");

	[Test]
	[Arguments("{\"sort\":\"\\ud800\"}")]
	[Arguments("{\"\\ud800\":1}")]
	[Arguments("{\"sort\":[\"\\udfff\"]}")]
	public async Task A_string_that_is_not_text_is_a_400_not_a_500(string json)
	{
		await using var host = await Host.Start(html: false);

		var (response, _) = await Ask(host, json);

		((int)response.StatusCode).Should().BeInRange(400, 499);
	}

	[Test]
	public async Task A_body_is_the_query_record_and_answers_as_get_does()
	{
		await using var host = await Host.Start(html: false);

		var (response, body) = await Ask(host, "{\"sort\":\"-weight,name\",\"limit\":5}");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		body.Should().Be(await Get(host, "/pebbles?sort=-weight,name&limit=5"));
		host.Pebbles.Asked!.Sort.Fields.Select(f => (f.Field, f.Descending)).Should().Equal((PebbleField.Weight, true), (PebbleField.Name, false));
	}

	[Test]
	public async Task A_rule_of_the_record_refuses_it_the_same_way()
	{
		await using var host = await Host.Start(html: false);

		var (response, body) = await Ask(host, "{\"sort\":\"colour\"}");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		body.Should().Be(await Get(host, "/pebbles?sort=colour"));
	}

	[Test]
	[Arguments(null, 415)]
	[Arguments("text/plain", 415)]
	public async Task A_query_without_application_json_is_refused(string? type, int status)
	{
		await using var host = await Host.Start(html: false);

		var (response, _) = await Ask(host, "{}", type);

		((int)response.StatusCode).Should().Be(status);
		response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
	}

	[Test]
	[Arguments("{")]
	[Arguments("[1,2]")]
	[Arguments("{\"sort\":{\"by\":\"name\"}}")]
	public async Task A_body_that_is_not_a_flat_object_is_a_400(string json)
	{
		await using var host = await Host.Start(html: false);

		var (response, _) = await Ask(host, json);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task A_list_says_it_accepts_a_query_and_a_list_with_no_record_does_not_have_one()
	{
		await using var host = await Host.Start(html: false);

		using var list = await host.Send(HttpMethod.Get, "/pebbles");
		var (without, _) = await Ask(host, "{}", path: "/widgets");

		list.Headers.GetValues("Accept-Query").Should().Equal("\"application/json\"");
		without.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	public async Task Whatever_the_record_says_a_body_and_an_address_get_the_same_answer()
	{
		await using var host = await Host.Start(html: false);
		var field = Gen.Bool.Select(b => b ? "name" : "weight");
		var sort = Gen.Select(Gen.Bool, field).List[1, 2].Select(l => string.Join(",", l.Select(x => (x.Item1 ? "-" : "") + x.Item2).Distinct()));
		var scenario = Gen.Select(sort, Gen.Int[1, 5], Gen.Bool);
		var failures = new List<string>();
		foreach (var (order, limit, total) in Enumerable.Range(0, 25).Select(_ => scenario.Single()))
		{
			var (response, body) = await Ask(host, $"{{\"sort\":\"{order}\",\"limit\":{limit},\"total\":{(total ? "true" : "false")}}}");
			var expected = await Get(host, $"/pebbles?sort={order}&limit={limit}&total={(total ? "true" : "false")}");
			if (body != expected)
				failures.Add($"{order} {limit} {total}: {response.StatusCode}");
		}

		failures.Should().BeEmpty();
	}
}
