using System.Net;
using AwesomeAssertions;
using Club.Web;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>The members' directory: the example for what Plumb does in the browser.</summary>
public class ClubTests
{
	private static Server<ClubMarker> Start() => new();

	private static object Member(string nickname) => new { name = "Ada", nickname, email = "ada@example.test", joined = "2026-01-01" };

	[Test]
	public async Task The_directory_is_searched_and_scrolled()
	{
		await using var server = Start();

		var page = await server.Page("/members");
		var next = await server.Page("/members?cursor=25");

		page.Should().Contain("<form class=\"search\"").And.Contain("id=\"member-25\"").And.NotContain("id=\"member-26\"");
		page.Should().Contain("hx-get=\"/members?cursor=25\"").And.Contain("hx-trigger=\"revealed, click\"");
		page.Should().Contain("<style>@layer plumb");
		next.Should().Contain("id=\"member-26\"").And.NotContain("id=\"member-25\"");
	}

	[Test]
	public async Task The_directory_is_sorted_sized_and_counted()
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Get, "/members?sort=-joined&limit=2&total=true");
		using var refused = await server.Send(HttpMethod.Get, "/members?sort=password");
		using var page = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());

		page.RootElement.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetInt32()).Should().Equal(200, 199);
		page.RootElement.GetProperty("total").GetInt32().Should().Be(200);
		response.Headers.GetValues("Link").Should().Equal("</members?sort=-joined&limit=2&total=true&cursor=2>; rel=\"next\"");
		refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	[Arguments("admin", HttpStatusCode.BadRequest)]
	[Arguments("ada", HttpStatusCode.BadRequest)]
	[Arguments("countess", HttpStatusCode.NoContent)]
	public async Task A_client_asks_whether_someone_could_join(string nickname, HttpStatusCode status)
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Post, "/members/_validate", json: Member(nickname));

		response.StatusCode.Should().Be(status);
		(await server.Page("/members?cursor=200")).Should().NotContain("id=\"member-201\"");
	}

	[Test]
	public async Task The_join_form_has_the_inputs_the_annotations_ask_for_and_adds_a_member()
	{
		await using var server = Start();

		var form = await server.Page("/members/new");
		using var response = await server.Post(
			"/members",
			"/members/new",
			("Name", "Ada"),
			("Nickname", "countess"),
			("Email", "ada@example.test"),
			("Joined", "2026-01-01"),
			("Experience", "7")
		);

		form.Should().Contain("type=\"email\"").And.Contain("type=\"date\"").And.Contain("type=\"range\"").And.Contain("minlength=\"2\"");
		form.Should().Contain("hx-post=\"/members/_validate?field=Nickname\"");
		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		response.Headers.Location!.OriginalString.Should().Be("/members/201");
	}

	[Test]
	public async Task A_password_that_is_refused_is_not_written_back()
	{
		await using var server = Start();

		using var response = await server.Post("/members/1/set-password", "/members/1", ("Password", "correct horse"), ("Repeat", "wrong horse!"));
		var page = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		page.Should().Contain("The two passwords differ.").And.NotContain("correct horse").And.NotContain("wrong horse!");
	}
}
