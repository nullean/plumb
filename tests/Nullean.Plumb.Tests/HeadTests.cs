using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

/// <summary>A link checker, a cache and <c>curl -I</c> ask with <c>HEAD</c>: the answer of a <c>GET</c> without its body.</summary>
public class HeadTests
{
	[Test]
	public async Task A_list_answers_head_with_the_status_and_headers_of_get_and_no_body()
	{
		await using var host = await Host.Start();

		using var get = await host.Send(HttpMethod.Get, "/books?cursor=2");
		using var head = await host.Send(HttpMethod.Head, "/books?cursor=2");

		head.StatusCode.Should().Be(HttpStatusCode.OK);
		head.Content.Headers.ContentType.Should().Be(get.Content.Headers.ContentType);
		(await get.Content.ReadAsStringAsync()).Should().NotBeEmpty();
		(await head.Content.ReadAsStringAsync()).Should().BeEmpty();
	}

	[Test]
	public async Task An_item_answers_head_with_its_version_and_a_missing_one_with_404()
	{
		await using var host = await Host.Start();

		using var head = await host.Send(HttpMethod.Head, "/memos/1");
		using var missing = await host.Send(HttpMethod.Head, "/memos/99");
		using var again = new HttpRequestMessage(HttpMethod.Head, "/memos/1");
		again.Headers.IfNoneMatch.Add(head.Headers.ETag!);
		using var unchanged = await host.Client.SendAsync(again);

		head.StatusCode.Should().Be(HttpStatusCode.OK);
		head.Headers.ETag!.Tag.Should().Be("\"1\"");
		(await head.Content.ReadAsStringAsync()).Should().BeEmpty();
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
	}

	[Test]
	public async Task A_download_answers_head_and_keeps_its_ranges()
	{
		await using var host = await Host.Start();
		using var ranged = new HttpRequestMessage(HttpMethod.Head, "/assets/1/content");
		ranged.Headers.Range = new RangeHeaderValue(2, 4);

		using var head = await host.Send(HttpMethod.Head, "/assets/1/content", "*/*");
		using var part = await host.Client.SendAsync(ranged);
		using var missing = await host.Send(HttpMethod.Head, "/assets/9/content", "*/*");

		head.StatusCode.Should().Be(HttpStatusCode.OK);
		head.Content.Headers.ContentDisposition!.FileName.Should().Be("ten.txt");
		head.Content.Headers.ContentLength.Should().Be(10);
		(await head.Content.ReadAsStringAsync()).Should().BeEmpty();
		part.StatusCode.Should().Be(HttpStatusCode.PartialContent);
		part.Content.Headers.ContentRange!.ToString().Should().Be("bytes 2-4/10");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Head_is_not_a_second_operation_in_the_api_description()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/openapi/v1.json");

		(await response.Content.ReadAsStringAsync()).Should().NotContain("\"head\"");
	}
}
