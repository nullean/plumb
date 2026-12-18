using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

[NotInParallel("csp-meter")]
public sealed class WebVitalsTests
{
	private static async Task<(WebApplication App, HttpClient Client)> Start()
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
		_ = builder.WebHost.UseTestServer();
		var app = builder.Build();
		_ = app.MapWebVitals();
		await app.StartAsync();
		return (app, app.GetTestClient());
	}

	private static Task<HttpResponseMessage> Post(HttpClient client, string json) =>
		client.PostAsync("/_plumb/vitals", new StringContent(json, Encoding.UTF8, "application/json"));

	[Test]
	public async Task A_string_that_is_not_text_is_a_400_and_not_a_500()
	{
		var (app, client) = await Start();
		await using var _ = app;

		var response = await Post(client, "{\"name\":\"\\ud800\",\"value\":1}");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task A_value_is_recorded_under_its_metric()
	{
		var taken = new ConcurrentQueue<(double Value, object? Metric)>();
		using var listener = new MeterListener();
		listener.InstrumentPublished = (i, l) =>
		{
			if (i.Name == "plumb.web.vital")
				l.EnableMeasurementEvents(i);
		};
		listener.SetMeasurementEventCallback<double>((_, v, tags, _) => taken.Enqueue((v, tags.ToArray().Single().Value)));
		listener.Start();
		var (app, client) = await Start();
		await using var _ = app;

		var response = await Post(client, "{\"name\":\"LCP\",\"value\":1234.5}");

		response.StatusCode.Should().Be(HttpStatusCode.NoContent);
		taken.Should().ContainSingle().Which.Should().Be((1234.5, "LCP"));
	}

	[Test]
	[Arguments("{\"name\":\"FID\",\"value\":1}")]
	[Arguments("{\"name\":\"LCP\",\"value\":-1}")]
	[Arguments("{\"name\":\"LCP\",\"value\":\"1\"}")]
	[Arguments("{\"name\":\"LCP\"}")]
	[Arguments("[1]")]
	[Arguments("nope")]
	public async Task Anything_else_is_a_bad_request(string json)
	{
		var (app, client) = await Start();
		await using var _ = app;

		(await Post(client, json)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task The_script_is_served_and_names_the_observers()
	{
		var (app, client) = await Start();
		await using var _ = app;

		var response = await client.GetAsync("/_plumb/vitals.js");
		var script = await response.Content.ReadAsStringAsync();

		response.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
		script.Should().Contain("largest-contentful-paint").And.Contain("layout-shift").And.Contain("sendBeacon");
	}

	[Test]
	public async Task Only_the_five_known_names_with_a_sane_number_are_accepted()
	{
		var (app, client) = await Start();
		await using var _ = app;

		await Gen.Select(Gen.OneOf("LCP", "CLS", "INP", "FCP", "TTFB", "FID", "lcp", "LC"), Gen.Double[-10, 2_000_000]).SampleAsync(
			async t =>
			{
				var value = t.Item2.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
				var response = await Post(client, $"{{\"name\":\"{t.Item1}\",\"value\":{value}}}");
				var known = t.Item1 is "LCP" or "CLS" or "INP" or "FCP" or "TTFB";
				response.StatusCode.Should().Be(known && t.Item2 is >= 0 and <= 1_000_000 ? HttpStatusCode.NoContent : HttpStatusCode.BadRequest);
			},
			iter: 200
		);
	}
}
