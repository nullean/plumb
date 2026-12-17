using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>Answers compressed for a client that accepts it, when the app asks for that.</summary>
public sealed class CompressionTests
{
	private static async Task<(HttpResponseMessage Response, byte[] Body)> Get(Host host, string path, string? encoding, string accept = "application/json")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		if (encoding is not null)
			request.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsByteArrayAsync());
	}

	private static string Inflate(string encoding, byte[] body)
	{
		using var input = new MemoryStream(body);
		using Stream stream = encoding == "br" ? new BrotliStream(input, CompressionMode.Decompress) : new GZipStream(input, CompressionMode.Decompress);
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	[Test]
	[Arguments("gzip", "application/json")]
	[Arguments("br", "application/json")]
	[Arguments("gzip", "text/html")]
	[Arguments("br", "text/markdown")]
	public async Task A_client_that_accepts_an_encoding_gets_the_same_answer_compressed(string encoding, string accept)
	{
		await using var host = await Host.Start(compress: true);
		var (plain, expected) = await Get(host, "/widgets/1", null, accept);

		var (response, body) = await Get(host, "/widgets/1", encoding, accept);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentEncoding.Should().Equal(encoding);
		response.Headers.Vary.Should().Contain("Accept-Encoding");
		plain.Content.Headers.ContentEncoding.Should().BeEmpty();
		var text = Inflate(encoding, body);
		// a page carries an antiforgery token that is different on each response
		if (accept == "text/html")
			text.Should().StartWith("<!DOCTYPE html>").And.Contain("First");
		else
			text.Should().Be(System.Text.Encoding.UTF8.GetString(expected));
	}

	[Test]
	public async Task A_problem_is_compressed_too_and_without_the_call_nothing_is()
	{
		await using var compressed = await Host.Start(compress: true);
		await using var plain = await Host.Start();

		var (missing, body) = await Get(compressed, "/widgets/99", "gzip");
		var (untouched, _) = await Get(plain, "/widgets/1", "gzip");

		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		missing.Content.Headers.ContentEncoding.Should().Equal("gzip");
		Inflate("gzip", body).Should().Contain("404");
		untouched.Content.Headers.ContentEncoding.Should().BeEmpty();
	}

	[Test]
	public async Task A_client_that_names_no_encoding_or_refuses_them_gets_it_plain()
	{
		await using var host = await Host.Start(compress: true);

		foreach (var header in new string?[] { null, "identity", "gzip;q=0", "compress" })
		{
			var (response, body) = await Get(host, "/widgets/1", header);

			response.Content.Headers.ContentEncoding.Should().BeEmpty();
			System.Text.Encoding.UTF8.GetString(body).Should().Contain("First");
		}
	}

	[Test]
	public async Task Whatever_an_item_says_it_comes_back_whole()
	{
		await using var host = await Host.Start(compress: true);
		var name = Gen.Char["abcdef <>&\"é"].List[1, 300].Select(c => "x" + string.Concat(c));
		foreach (var value in Enumerable.Range(0, 20).Select(_ => name.Single()))
		{
			using var create = new HttpRequestMessage(HttpMethod.Post, "/widgets") { Content = JsonContent.Create(new { name = value }) };
			create.Headers.Accept.ParseAdd("application/json");
			using var made = await host.Client.SendAsync(create);
			var id = System.Text.Json.JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

			var (response, body) = await Get(host, $"/widgets/{id}", "br");

			System.Text.Json.JsonDocument.Parse(Inflate("br", body)).RootElement.GetProperty("name").GetString().Should().Be(value);
		}
	}
}
