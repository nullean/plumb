using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>Many rows in one request: CSV or newline-delimited JSON, each made by the module's own Create.</summary>
public sealed class ImportTests
{
	private static Task<PlumbHost> Start() =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson();
			},
			app => app.MapModules()
		);

	private static async Task<(HttpResponseMessage Response, JsonNode? Body)> Import(PlumbHost host, string route, string body, string type = "text/csv")
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, route + "/import") { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
		request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
		request.Headers.Accept.ParseAdd("application/json");
		var response = await host.Client.SendAsync(request);
		var text = await response.Content.ReadAsStringAsync();
		return (response, text.Length == 0 ? null : JsonNode.Parse(text));
	}

	private static async Task<HttpStatusCode> Status(PlumbHost host, string path)
	{
		using var response = await host.SendAsync(HttpMethod.Get, path);
		return response.StatusCode;
	}

	[Test]
	public async Task Newline_delimited_JSON_makes_each_row_through_Create()
	{
		await using var host = await Start();

		var (response, body) = await Import(
			host,
			"/crates",
			"{\"name\":\"a\",\"weight\":1}\n\n{\"name\":\"b\",\"weight\":2}\r\n{\"name\":\"c\"}\n",
			"application/x-ndjson"
		);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		body!["created"]!.GetValue<int>().Should().Be(3);
		body["rejected"]!.AsArray().Should().BeEmpty();
		host.Service<CrateStore>().Items.Select(c => c.Name).Should().Equal("a", "b", "c");
	}

	[Test]
	public async Task A_CSV_is_read_by_the_entitys_own_types_and_a_quoted_cell_keeps_its_commas_quotes_and_line_breaks()
	{
		await using var host = await Start();

		var (response, body) = await Import(
			host,
			"/crates",
			"\uFEFFname,WEIGHT,sealed,packed,colour\r\n\"gear, \"\"big\"\"\nsecond line\",3,true,2026-01-02,Green\r\nbolt,,false,,0\r\n"
		);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		body!["created"]!.GetValue<int>().Should().Be(2);
		var items = host.Service<CrateStore>().Items;
		items[0]
			.Should()
			.BeEquivalentTo(new Crate
			{
				Id = 1,
				Name = "gear, \"big\"\nsecond line",
				Weight = 3,
				Sealed = true,
				Packed = new DateOnly(2026, 1, 2),
				Colour = Colour.Green
			});
		items[1].Should().BeEquivalentTo(new Crate { Id = 2, Name = "bolt", Colour = Colour.Red });
	}

	[Test]
	public async Task Nothing_is_made_unless_every_row_is_valid_and_each_bad_row_is_named()
	{
		await using var host = await Start();

		var (response, body) = await Import(host, "/crates", "name,weight\nok,1\n,2\nbad,-1\nalso ok,3\n");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		body!["title"]!.ToString().Should().Contain("2 of 4");
		var errors = body["errors"]!.AsObject();
		errors.Select(e => e.Key).Should().BeEquivalentTo(["rows[2].name", "rows[3].weight"]);
		errors["rows[2].name"]![0]!.ToString().Should().Be("A crate needs a name.");
		host.Service<CrateStore>().Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_cell_that_is_not_the_columns_type_is_that_rows_error_and_not_a_failure()
	{
		await using var host = await Start();

		var (response, body) = await Import(host, "/crates", "name,weight,packed\na,heavy,2026-01-01\nb,1,not a date\n");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		body!["errors"]!.AsObject().Select(e => e.Key).Should().BeEquivalentTo(["rows[1].weight", "rows[2].packed"]);
		host.Service<CrateStore>().Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_refusal_by_the_service_after_rows_were_made_is_a_409_that_says_how_many()
	{
		await using var host = await Start();

		var (response, body) = await Import(host, "/crates", "name\none\ntaken\nthree\n");

		response.StatusCode.Should().Be(HttpStatusCode.Conflict);
		body!["title"]!.ToString().Should().Contain("Row 2").And.Contain("1 before it");
		host.Service<CrateStore>().Items.Select(c => c.Name).Should().Equal("one");
	}

	[Test]
	public async Task AcceptValid_makes_the_valid_rows_and_reports_the_rest_as_a_207()
	{
		await using var host = await Start();

		var (response, body) = await Import(host, "/pallets", "name\na\n \ntaken\nb\n");

		response.StatusCode.Should().Be(HttpStatusCode.MultiStatus);
		body!["created"]!.GetValue<int>().Should().Be(2);
		var rejected = body["rejected"]!.AsArray();
		rejected.Select(r => r!["row"]!.GetValue<int>()).Should().Equal(2, 3);
		rejected[1]!["errors"]!["name"]![0]!.ToString().Should().Be("That name is taken.");
		host.Service<PalletStore>().Items.Select(p => p.Name).Should().Equal("a", "b");
	}

	[Test]
	public async Task One_rejected_row_among_the_accepted_is_a_207_and_none_is_a_200()
	{
		await using var host = await Start();

		var one = await Import(host, "/pallets", "name\na\ntaken\n");
		var none = await Import(host, "/pallets", "name\nb\nc\n");

		one.Response.StatusCode.Should().Be(HttpStatusCode.MultiStatus);
		none.Response.StatusCode.Should().Be(HttpStatusCode.OK);
		none.Body!["created"]!.GetValue<int>().Should().Be(2);
	}

	[Test]
	public async Task A_request_that_cannot_be_read_is_refused_as_a_whole()
	{
		await using var host = await Start();

		var type = await Import(host, "/crates", "name\na\n", "text/plain");
		var unknown = await Import(host, "/crates", "name,nope\na,1\n");
		var empty = await Import(host, "/crates", "name\n");
		var many = await Import(host, "/crates", "name\n1\n2\n3\n4\n5\n6\n");
		var json = await Import(host, "/crates", "{\"name\":\n", "application/x-ndjson");

		type.Response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
		unknown.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		unknown.Body!["title"]!.ToString().Should().Contain("'nope'");
		empty.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		many.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		many.Body!["title"]!.ToString().Should().Contain("At most 5");
		json.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Service<CrateStore>().Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_body_over_MaxBytes_is_a_413_and_makes_nothing()
	{
		await using var host = await Start();

		var (response, _) = await Import(host, "/pallets", "name\n" + string.Concat(Enumerable.Repeat("pallet\n", 60)));

		response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
		host.Service<PalletStore>().Items.Should().BeEmpty();
	}

	[Test]
	public async Task A_module_that_did_not_ask_has_no_import()
	{
		await using var host = await Start();

		var (response, _) = await Import(host, "/widgets", "name\na\n");

		response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	public async Task A_row_that_is_a_string_that_is_not_text_is_that_rows_error_and_never_a_500()
	{
		await using var host = await Start();

		var (response, _) = await Import(host, "/crates", "{\"name\":\"\\ud800\"}\n", "application/x-ndjson");

		((int)response.StatusCode).Should().BeLessThan(500);
	}

	[Test]
	public async Task Whatever_the_names_are_a_CSV_of_them_comes_back_as_they_were_written()
	{
		await using var host = await Start();

		await Gen
			.String[1, 12]
			.Where(s => !string.IsNullOrWhiteSpace(s) && s != "taken")
			.Array[1, 5]
			.SampleAsync(
				async names =>
				{
					host.Service<CrateStore>().Items.Clear();
					var csv = "name\r\n" + string.Join("\r\n", names.Select(n => "\"" + n.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")) + "\r\n";
					var (response, body) = await Import(host, "/crates", csv);

					response.StatusCode.Should().Be(HttpStatusCode.OK);
					body!["created"]!.GetValue<int>().Should().Be(names.Length);
					host.Service<CrateStore>().Items.Select(c => c.Name).Should().Equal(names);
				},
				iter: 60,
				threads: 1
			);
	}
}
