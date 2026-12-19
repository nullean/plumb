using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>A date on a default page is a <c>&lt;time datetime&gt;</c>, so what shows it is not all there is.</summary>
public sealed class TimeElementTests
{
	[Test]
	public async Task A_date_is_a_time_element_on_the_list_and_on_the_item_and_text_that_looks_like_one_is_not()
	{
		await using var host = await Host.Start();
		using var put = await host.Send(HttpMethod.Put, "/widgets/1", body: """{"name":"2026-01-02","due":"2026-03-04"}""");

		var list = await (await host.Send(HttpMethod.Get, "/widgets", "text/html")).Content.ReadAsStringAsync();
		var item = await (await host.Send(HttpMethod.Get, "/widgets/1", "text/html")).Content.ReadAsStringAsync();

		foreach (var html in new[] { list, item })
		{
			html.Should().Contain("<time datetime=\"2026-03-04\">");
			html.Should().NotContain("<time datetime=\"2026-01-02\">");
		}
	}

	[Test]
	public async Task A_widget_without_a_date_has_no_time_element()
	{
		await using var host = await Host.Start();
		using var put = await host.Send(HttpMethod.Put, "/widgets/1", body: """{"name":"x"}""");

		var item = await (await host.Send(HttpMethod.Get, "/widgets/1", "text/html")).Content.ReadAsStringAsync();

		item.Should().NotContain("<time");
	}

	[Test]
	public async Task Whatever_the_date_the_element_holds_the_date_that_was_set()
	{
		await using var host = await Host.Start();

		await Gen.Int[0, 3_652_058].SampleAsync(
			async days =>
			{
				var date = DateOnly.FromDayNumber(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				using var put = await host.Send(HttpMethod.Put, "/widgets/1", body: $$"""{"name":"x","due":"{{date}}"}""");
				var item = await (await host.Send(HttpMethod.Get, "/widgets/1", "text/html")).Content.ReadAsStringAsync();

				item.Should().Contain($"<time datetime=\"{date}\">");
			},
			iter: 60,
			threads: 1
		);
	}
}
