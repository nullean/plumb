using System.Net;
using System.Net.Http.Json;
using System.Text;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary><c>Accept: text/csv</c>: a list as a file a spreadsheet opens, from the field information of the HTML pages.</summary>
public sealed class CsvTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Ask(Host host, string path, string accept = "text/csv")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		var response = await host.Client.SendAsync(request);
		return (response, await response.Content.ReadAsStringAsync());
	}

	// RFC 4180: what a spreadsheet does with the file
	private static List<List<string>> Parse(string text)
	{
		var rows = new List<List<string>>();
		var row = new List<string>();
		var cell = new StringBuilder();
		var quoted = false;
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (quoted)
			{
				if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
				{
					_ = cell.Append('"');
					i++;
				}
				else if (c == '"')
					quoted = false;
				else
					_ = cell.Append(c);
			}
			else if (c == '"')
				quoted = true;
			else if (c == ',')
			{
				row.Add(cell.ToString());
				_ = cell.Clear();
			}
			else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
			{
				row.Add(cell.ToString());
				_ = cell.Clear();
				rows.Add(row);
				row = [];
				i++;
			}
			else
				_ = cell.Append(c);
		}
		return rows;
	}

	[Test]
	public async Task A_list_is_a_header_row_and_a_row_for_each_item_as_a_download()
	{
		await using var host = await Host.Start();

		var (response, body) = await Ask(host, "/widgets");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.ToString().Should().Be("text/csv; charset=utf-8");
		response.Content.Headers.ContentDisposition!.FileName.Should().Be("widgets.csv");
		response.Headers.Vary.Should().Contain("Accept");
		var rows = Parse(body);
		rows[0].Should().StartWith("Name", "Quantity");
		rows[1].Should().StartWith("First", "1");
		rows.Should().HaveCount(2);
	}

	[Test]
	public async Task A_browser_and_a_write_are_not_changed()
	{
		await using var host = await Host.Start();

		var (page, _) = await Ask(host, "/widgets", "text/html,*/*;q=0.8");
		var (missing, _) = await Ask(host, "/widgets/99");

		page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Whatever_a_name_says_a_spreadsheet_reads_it_back_and_never_as_a_formula()
	{
		await using var host = await Host.Start();
		var name = Gen.Char["ab ,\"\r\n=+-@\t'"].List[1, 12].Select(c => "x" + string.Concat(c));
		var names = name.List[1, 5];
		foreach (var written in Enumerable.Range(0, 30).Select(_ => names.Single()))
		{
			var made = new List<string>();
			foreach (var value in written)
			{
				// a leading character that a spreadsheet takes for a formula, as a person might type it
				var text = Gen.Bool.Single() ? "=" + value : value;
				using var create = new HttpRequestMessage(HttpMethod.Post, "/widgets") { Content = JsonContent.Create(new { name = text }) };
				create.Headers.Accept.ParseAdd("application/json");
				using var created = await host.Client.SendAsync(create);
				created.StatusCode.Should().Be(HttpStatusCode.Created);
				made.Add(text);
			}

			var (_, body) = await Ask(host, "/widgets");

			var rows = Parse(body);
			// the first widget is the seeded one
			var cells = rows.Skip(1).Select(r => r[0]).ToList();
			foreach (var text in made)
			{
				var expected = text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
				cells.Should().Contain(expected);
			}
			cells.Where(c => c.Length > 0 && c[0] is '=' or '+' or '-' or '@').Should().BeEmpty();
		}
	}
}
