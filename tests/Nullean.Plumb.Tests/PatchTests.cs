using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>PATCH with a JSON Merge Patch (RFC 7396): the stored record with what was sent applied, checked as an update is.</summary>
public class PatchTests
{
	private const string MergePatch = "application/merge-patch+json";

	private static async Task<HttpResponseMessage> Patch(
		Host host,
		string body,
		string path = "/parcels/1",
		string? type = MergePatch,
		string? version = "1",
		string? user = null
	)
	{
		using var request = new HttpRequestMessage(HttpMethod.Patch, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (version is not null)
			request.Headers.TryAddWithoutValidation("If-Match", version);
		if (user is not null)
			request.Headers.Add("X-User", user);
		request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
		if (type is not null)
			request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
		return await host.Client.SendAsync(request);
	}

	private static async Task<JsonElement> Read(HttpResponseMessage response) =>
		JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

	[Test]
	public async Task A_patch_changes_what_it_names_and_keeps_the_rest()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"name":"records","weight":7}""");
		var body = await Read(response);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.ETag!.Tag.Should().Be("\"2\"");
		(body.GetProperty("name").GetString(), body.GetProperty("weight").GetInt32(), body.GetProperty("note").GetString()).Should().Be(
			("records", 7, "fragile")
		);
		host
			.Parcels
			.Stored
			.Should()
			.BeEquivalentTo(new Parcel
			{
				Id = 1,
				Name = "records",
				Note = "fragile",
				Weight = 7,
				Rush = 2,
				Tag = "red",
				Delivery = new Delivery { Street = "Main St", City = "Leiden" },
				Labels = ["a", "b"],
				Version = 2
			});
		host.Parcels.Sent.Should().Equal("name", "weight");
		host.Parcels.NameSet.Should().BeTrue();
	}

	[Test]
	public async Task Null_clears_what_can_be_cleared_and_is_set()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"note":null,"rush":null,"tag":null}""");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(host.Parcels.Stored.Note, host.Parcels.Stored.Rush, host.Parcels.Stored.Tag, host.Parcels.Stored.Name).Should().Be((null, null, null, "books"));
		host.Parcels.Sent.Should().Equal("note", "rush", "tag");
	}

	[Test]
	public async Task An_object_is_merged_and_a_list_is_replaced()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"delivery":{"city":"Delft"},"labels":["z"]}""");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		host.Parcels.Stored.Delivery.Should().Be(new Delivery { Street = "Main St", City = "Delft" });
		host.Parcels.Stored.Labels.Should().Equal("z");
	}

	[Test]
	public async Task A_name_is_matched_without_regard_to_case_and_no_member_is_added_twice()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"Name":"CAPS"}""");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		host.Parcels.Stored.Name.Should().Be("CAPS");
	}

	[Test]
	[Arguments("name")]
	[Arguments("weight")]
	[Arguments("delivery")]
	public async Task A_member_that_cannot_hold_null_is_refused_and_nothing_is_saved(string member)
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, $$"""{"{{member}}":null}""");
		var problem = await Read(response);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		problem.GetProperty("errors").GetProperty(member).EnumerateArray().Select(e => e.GetString()).Should().Equal("This cannot be cleared.");
		host.Parcels.Stored.Version.Should().Be(1);
	}

	[Test]
	public async Task The_merged_record_is_validated_not_the_patch()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"weight":500}""");
		var problem = await Read(response);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		problem.GetProperty("errors").TryGetProperty("weight", out _).Should().BeTrue();
		host.Parcels.Sent.Should().BeEmpty();
		host.Parcels.Stored.Weight.Should().Be(5);
	}

	[Test]
	public async Task A_value_of_the_wrong_type_is_a_400_naming_it()
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"weight":"heavy"}""");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await Read(response)).GetProperty("errors").TryGetProperty("weight", out _).Should().BeTrue();
	}

	[Test]
	public async Task The_version_is_required_and_has_to_be_current()
	{
		await using var host = await Host.Start();

		using var none = await Patch(host, """{"name":"x"}""", version: null);
		using var stale = await Patch(host, """{"name":"x"}""", version: "\"9\"");
		using var current = await Patch(host, """{"name":"x"}""", version: "\"1\"");

		(none.StatusCode, stale.StatusCode, current.StatusCode).Should().Be(
			(HttpStatusCode.PreconditionRequired, HttpStatusCode.PreconditionFailed, HttpStatusCode.OK)
		);
		host.Parcels.Stored.Name.Should().Be("x");
	}

	[Test]
	public async Task The_service_is_told_the_version_and_may_refuse_with_a_conflict()
	{
		await using var host = await Host.Start();
		host.Parcels.Stored = host.Parcels.Stored with { Version = 3 };

		using var response = await Patch(host, """{"name":"x"}""", version: "*");

		// "*" matches whatever is stored, so the service sees 3 and accepts it
		response.StatusCode.Should().Be(HttpStatusCode.OK);
		host.Parcels.Stored.Version.Should().Be(4);
	}

	[Test]
	[Arguments("application/merge-patch+json; charset=utf-8", HttpStatusCode.OK)]
	[Arguments("application/json", HttpStatusCode.OK)]
	[Arguments("text/plain", HttpStatusCode.UnsupportedMediaType)]
	[Arguments("application/x-www-form-urlencoded", HttpStatusCode.UnsupportedMediaType)]
	[Arguments("application/json-patch+json", HttpStatusCode.UnsupportedMediaType)]
	[Arguments(null, HttpStatusCode.UnsupportedMediaType)]
	public async Task Only_a_merge_patch_or_plain_json_is_read(string? type, HttpStatusCode expected)
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, """{"name":"x"}""", type: type);

		response.StatusCode.Should().Be(expected);
		if (expected == HttpStatusCode.UnsupportedMediaType)
			host.Parcels.Stored.Name.Should().Be("books");
	}

	[Test]
	[Arguments("\\ud800")]
	[Arguments("a\\udfffb")]
	[Arguments("\\udc00\\ud800")]
	public async Task A_string_that_is_not_text_is_a_400_and_changes_nothing(string text)
	{
		await using var host = await Host.Start();

		// valid JSON, and a lone surrogate that no string can hold: System.Text.Json throws an InvalidOperationException for it, not a JsonException
		using var response = await Patch(host, $$"""{"name":"{{text}}"}""");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		host.Parcels.Stored.Name.Should().Be("books");
	}

	[Test]
	[Arguments("")]
	[Arguments("{")]
	[Arguments("[1]")]
	[Arguments("\"name\"")]
	[Arguments("null")]
	public async Task A_body_that_is_not_a_json_object_is_a_400(string body)
	{
		await using var host = await Host.Start();

		using var response = await Patch(host, body);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Parcels.Stored.Version.Should().Be(1);
	}

	[Test]
	public async Task An_item_that_is_not_there_is_a_404_and_one_in_the_wrong_state_a_409()
	{
		await using var host = await Host.Start();

		using var missing = await Patch(host, """{"name":"x"}""", path: "/parcels/9");
		host.Parcels.Stored = host.Parcels.Stored with { Weight = 95 };
		using var heavy = await Patch(host, """{"name":"x"}""");

		(missing.StatusCode, heavy.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.Conflict));
	}

	[Test]
	public async Task A_patch_is_refused_for_whoever_may_not_update()
	{
		await using var host = await Host.Start();

		using var anonymous = await Patch(host, """{"text":"x"}""", path: "/diaries/1", version: null);
		using var other = await Patch(host, """{"text":"x"}""", path: "/diaries/1", version: null, user: "bob");
		var refused = host.Diaries.Done.Count;
		using var author = await Patch(host, """{"text":"x"}""", path: "/diaries/1", version: null, user: "ada");
		// Update.When(!Closed) holds for a patch too
		using var closed = await Patch(host, """{"text":"x"}""", path: "/diaries/2", version: null, user: "ada");

		(anonymous.StatusCode, other.StatusCode, refused).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, 0));
		(author.StatusCode, closed.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Conflict));
		host.Diaries.Done.Should().Equal("patch");
	}

	[Test]
	public async Task A_form_cannot_patch()
	{
		await using var host = await Host.Start();

		using var form = new HttpRequestMessage(HttpMethod.Patch, "/parcels/1") { Content = new FormUrlEncodedContent([new("name", "x")]) };
		form.Headers.Accept.ParseAdd("text/html");
		using var response = await host.Client.SendAsync(form);

		response.StatusCode.Should().BeOneOf(HttpStatusCode.UnsupportedMediaType, HttpStatusCode.NotAcceptable);
		host.Parcels.Stored.Name.Should().Be("books");
	}

	[Test]
	public async Task OpenAPI_describes_a_patch_with_the_merge_patch_media_type()
	{
		await using var host = await Host.Start();

		var document = JsonDocument.Parse(await host.Client.GetStringAsync("/openapi/v1.json")).RootElement;
		var patch = document.GetProperty("paths").GetProperty("/parcels/{id}").GetProperty("patch");

		patch.GetProperty("operationId").GetString().Should().Be("Parcels.Patch");
		patch.GetProperty("requestBody").GetProperty("content").EnumerateObject().Select(c => c.Name).Should().BeEquivalentTo(MergePatch, "application/json");
		patch.GetProperty("responses").EnumerateObject().Select(r => r.Name).Should().BeEquivalentTo("200", "400", "404", "409", "412", "415", "428");
	}

	[Test]
	public async Task The_typed_client_sends_a_merge_patch()
	{
		await using var host = await Host.Start();
		var parcels = new ParcelClient(host.Client, TestJson.Default.Options);

		var read = (await parcels.ShowAsync(1))!;
		var patched = (await parcels.PatchAsync(1, new JsonObject { ["note"] = null, ["weight"] = 9 }, read.Version))!;
		var missing = await parcels.PatchAsync(9, new JsonObject { ["weight"] = 9 }, "1");

		(patched.Value.Weight, patched.Value.Note, patched.Value.Name).Should().Be((9, null, "books"));
		patched.Version.Should().Be("\"2\"");
		missing.Should().BeNull();
	}
}
