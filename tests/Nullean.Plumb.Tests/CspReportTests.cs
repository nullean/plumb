using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>What browsers say about a policy that blocked something, logged and counted.</summary>
[NotInParallel("csp-meter")]
public sealed class CspReportTests
{
	private static async Task<(HttpStatusCode Status, List<string> Directives)> Post(string body, string type)
	{
		var seen = new List<string>();
		using var listener = new MeterListener();
		listener.InstrumentPublished = (instrument, l) =>
		{
			if (instrument.Name == "plumb.csp.violations")
				l.EnableMeasurementEvents(instrument);
		};
		listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
		{
			foreach (var tag in tags)
			{
				if (tag.Key == "directive")
					lock (seen)
						seen.Add((string)tag.Value!);
			}
		});
		listener.Start();
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson();
		await using var app = builder.Build();
		app.MapModules();
		_ = app.MapCspReports();
		await app.StartAsync();
		using var content = new StringContent(body, Encoding.UTF8);
		content.Headers.ContentType = new(type);
		using var response = await app.GetTestClient().PostAsync("/_plumb/csp", content);
		listener.RecordObservableInstruments();
		lock (seen)
			return (response.StatusCode, [.. seen]);
	}

	[Test]
	[Arguments("{\"csp-report\":{\"effective-directive\":\"\\ud800\",\"blocked-uri\":\"x\"}}", "application/csp-report")]
	[Arguments("[{\"type\":\"csp-violation\",\"body\":{\"effectiveDirective\":\"\\udfff\"}}]", "application/reports+json")]
	public async Task A_string_that_is_not_text_is_refused_and_not_a_500(string body, string type)
	{
		var (status, seen) = await Post(body, type);

		((int)status).Should().BeInRange(400, 499);
		seen.Should().BeEmpty();
	}

	[Test]
	public async Task The_report_uri_body_is_counted_by_its_directive()
	{
		var (status, seen) = await Post(
			"{\"csp-report\":{\"effective-directive\":\"script-src-elem\",\"blocked-uri\":\"https://evil.example/x.js\"}}",
			"application/csp-report"
		);

		status.Should().Be(HttpStatusCode.NoContent);
		seen.Should().Equal("script-src-elem");
	}

	[Test]
	public async Task The_reporting_api_body_counts_each_report()
	{
		var (status, seen) = await Post(
			"[{\"type\":\"csp-violation\",\"body\":{\"effectiveDirective\":\"img-src\",\"blockedURL\":\"inline\"}},{\"type\":\"deprecation\",\"body\":{}},{\"type\":\"csp-violation\",\"body\":{\"effectiveDirective\":\"style-src\"}}]",
			"application/reports+json"
		);

		status.Should().Be(HttpStatusCode.NoContent);
		seen.Should().Equal("img-src", "style-src");
	}

	[Test]
	[Arguments("{", "application/csp-report")]
	[Arguments("{}", "application/csp-report")]
	[Arguments("[]", "application/reports+json")]
	[Arguments("[1,2]", "application/reports+json")]
	[Arguments("{\"csp-report\":{\"blocked-uri\":\"x\"}}", "application/csp-report")]
	[Arguments("{\"csp-report\":{\"effective-directive\":\"img-src\"}}", "text/plain")]
	public async Task Anything_that_is_not_a_report_is_a_400_and_counts_nothing(string body, string type)
	{
		var (status, seen) = await Post(body, type);

		status.Should().Be(HttpStatusCode.BadRequest);
		seen.Should().BeEmpty();
	}

	[Test]
	public async Task Whatever_a_stranger_sends_the_tag_is_a_short_directive_name_or_other()
	{
		var directive = Gen.Char["abz-_ A9;'\"<>é"].List[0, 60].Select(c => string.Concat(c));
		foreach (var value in Enumerable.Range(0, 40).Select(_ => directive.Single()))
		{
			var body = JsonSerializer.Serialize(new Dictionary<string, object>
			{
				["csp-report"] = new Dictionary<string, string> { ["effective-directive"] = value }
			});

			var (status, seen) = await Post(body, "application/csp-report");

			status.Should().Be(HttpStatusCode.NoContent);
			seen.Should().ContainSingle().Which.Should().MatchRegex("^([a-z-]{1,40}|other)$");
		}
	}

	[Test]
	[Arguments("script-src", "script-src")]
	[Arguments("Script-Src-Elem 'self'", "script-src-elem")]
	[Arguments("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "other")]
	[Arguments("a1", "other")]
	public async Task A_directive_is_its_first_word_lowercased_and_limited_to_forty_letters(string sent, string counted)
	{
		var body = JsonSerializer.Serialize(new Dictionary<string, object>
		{
			["csp-report"] = new Dictionary<string, string> { ["effective-directive"] = sent }
		});

		var (_, seen) = await Post(body, "application/csp-report");

		seen.Should().Equal(counted);
	}
}
