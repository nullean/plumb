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
		page.Should().Contain("/_plumb/styles.");
		next.Should().Contain("id=\"member-26\"").And.NotContain("id=\"member-25\"");
	}

	[Test]
	public async Task An_unknown_address_is_a_page_in_the_default_layout_for_a_browser()
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Get, "/nosuch", "text/html");
		var html = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.NotFound);
		html.Should().Contain("<h1>Page not found</h1>").And.Contain("/_plumb/styles.").And.Contain("<div id=\"plumb-notices\" aria-live=\"polite\">");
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
	[Arguments("garbage")]
	[Arguments("-5")]
	[Arguments("1.5")]
	[Arguments("99999999999")]
	public async Task A_cursor_that_is_not_one_is_a_400_that_names_it_and_not_the_first_page(string cursor)
	{
		await using var server = Start();

		using var response = await server.Send(HttpMethod.Get, $"/members?cursor={cursor}");
		using var past = await server.Send(HttpMethod.Get, "/members?cursor=99999999");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await response.Content.ReadAsStringAsync()).Should().Contain("\"cursor\"");
		past.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task The_directory_has_sortable_headers_and_numbered_pages_once_it_is_counted_and_sorted()
	{
		await using var server = Start();

		var plain = await server.Page("/members");
		var counted = await server.Page("/members?total=true");
		var sorted = await server.Page("/members?sort=-joined&total=true&limit=10&cursor=20");

		// in id order a cursor is the last id, which says nothing of page 3: the total shows, the way forward is still "Load more"
		plain
			.Should()
			.Contain("Count the members")
			.And
			.Contain("<th scope=\"col\"><a href=\"/members?sort=name\"")
			.And
			.Contain("hx-trigger=\"revealed, click\"");
		counted
			.Should()
			.Contain("<span class=\"total\">200 in all</span>")
			.And
			.Contain("data-plumb-more")
			.And
			.NotContain("aria-current")
			.And
			.NotContain("Count the members");
		sorted.Should().Contain("aria-sort=\"descending\"").And.Contain("<span aria-current=\"page\">3</span>").And.Contain("hx-select-oob=\"#plumb-shown\"");
		sorted.Should().Contain("href=\"/members?sort=-joined&amp;total=true&amp;limit=10&amp;cursor=30\" rel=\"next\"").And.NotContain("data-plumb-more");
		sorted.Should().Contain("<a href=\"/members?sort=-joined&amp;total=true&amp;limit=10\"").And.Contain(">20</a>");
		sorted.Should().Contain("<th scope=\"col\">Status</th>");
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

	[Test]
	public async Task A_member_is_patched_with_what_changes_and_the_merged_member_is_checked()
	{
		await using var server = Start();
		using var before = await server.Send(HttpMethod.Get, "/members/1");
		var name = System.Text.Json.JsonDocument.Parse(await before.Content.ReadAsStringAsync()).RootElement.GetProperty("name").GetString();

		async Task<HttpResponseMessage> Patch(string body)
		{
			using var request = new HttpRequestMessage(HttpMethod.Patch, "/members/1")
			{
				Content = new StringContent(body, System.Text.Encoding.UTF8, "application/merge-patch+json")
			};
			request.Headers.Accept.ParseAdd("application/json");
			return await server.Client.SendAsync(request);
		}

		using var changed = await Patch("""{"bio":"Plays on Sundays."}""");
		using var refused = await Patch("""{"experience":99}""");
		using var cleared = await Patch("""{"bio":null}""");
		using var nameless = await Patch("""{"name":null}""");
		var member = System.Text.Json.JsonDocument.Parse(await changed.Content.ReadAsStringAsync()).RootElement;

		(changed.StatusCode, member.GetProperty("bio").GetString(), member.GetProperty("name").GetString()).Should().Be(
			(HttpStatusCode.OK, "Plays on Sundays.", name)
		);
		(refused.StatusCode, cleared.StatusCode, nameless.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.BadRequest));
		(await refused.Content.ReadAsStringAsync()).Should().Contain("Experience is 0 to 10.");
	}
}
