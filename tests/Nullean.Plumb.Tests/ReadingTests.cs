using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class ReadingTests
{
	private static async Task<(HttpStatusCode Status, string Body, string? Stored)> Put(byte[] body)
	{
		await using var host = await Host.Start();
		using var request = new HttpRequestMessage(HttpMethod.Put, "/widgets/1") { Content = new ByteArrayContent(body) };
		request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
		request.Headers.Accept.ParseAdd("application/json");
		using var response = await host.Client.SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync(), host.Widgets.Find(1)?.Name);
	}

	[Test]
	[Arguments("""{"name":"x"} tail""")]
	[Arguments("""{"name":"x"}{}""")]
	[Arguments("""{"name":"x",}""")]
	[Arguments("""{"name":"x"} // why""")]
	[Arguments("")]
	public async Task A_body_that_is_not_json_says_so(string body)
	{
		var (status, answer, stored) = await Put(Encoding.UTF8.GetBytes(body));

		status.Should().Be(HttpStatusCode.BadRequest);
		answer.Should().Contain("The body is not valid JSON.");
		stored.Should().Be("First");
	}

	[Test]
	public async Task A_byte_order_mark_is_answered_the_way_it_always_was()
	{
		var (status, answer, stored) = await Put([0xEF, 0xBB, 0xBF, .. """{"name":"Marked"}"""u8]);

		status.Should().Be(HttpStatusCode.BadRequest);
		answer.Should().Contain("The body is not valid JSON.");
		stored.Should().Be("First");
	}

	[Test]
	public async Task A_body_far_larger_than_one_buffer_arrives_whole()
	{
		var name = new string('n', 300_000);

		var (status, _, stored) = await Put(Encoding.UTF8.GetBytes($$"""{"name":"{{name}}"}"""));

		status.Should().Be(HttpStatusCode.OK);
		stored.Should().Be(name);
	}
}
