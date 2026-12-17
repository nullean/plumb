using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb.Tests;

/// <summary>What an observer of <c>Nullean.Plumb</c> sees: spans, metrics and the log lines of a refusal.</summary>
[NotInParallel("csp-meter")]
public class TelemetryTests
{
	private sealed record Log(LogLevel Level, string Message);

	private sealed class Capture : ILoggerProvider, ILogger
	{
		public ConcurrentQueue<Log> Lines { get; } = new();

		public ILogger CreateLogger(string categoryName) =>
			categoryName == "Nullean.Plumb" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Enqueue(new Log(logLevel, formatter(state, exception)));

		public void Dispose()
		{ }
	}

	private static async Task<(Host Host, Capture Logs)> Start(bool validate = false)
	{
		var logs = new Capture();
		var host = await Host.Start(validate: validate, configure: builder =>
		{
			_ = builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Debug);
			_ = builder.Logging.AddProvider(logs);
		});
		return (host, logs);
	}

	private static async Task<HttpResponseMessage> Send(
		Host host,
		HttpMethod method,
		string path,
		string? body = null,
		string? key = null,
		string? ifMatch = null
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd("application/json");
		// the server joins the test's trace, which is how a test finds its own spans among those of tests running with it
		if (Activity.Current?.Id is { } parent)
			request.Headers.Add("traceparent", parent);
		if (key is not null)
			request.Headers.Add("Idempotency-Key", key);
		if (ifMatch is not null)
			request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
		if (body is not null)
			request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request);
	}

	private static readonly ActivitySource Tests = new("Nullean.Plumb.Tests.Telemetry");

	/// <summary>Records the spans of Plumb made under one root, so tests running together do not see each other's.</summary>
	private sealed class Spans : IDisposable
	{
		private readonly ActivityListener _listener;
		private readonly Activity _root;

		public Spans()
		{
			_listener = new ActivityListener
			{
				ShouldListenTo = s => s.Name is "Nullean.Plumb" or "Nullean.Plumb.Tests.Telemetry" or "Microsoft.AspNetCore",
				Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
				ActivityStopped = a =>
				{
					if (a.Source.Name == "Nullean.Plumb")
						Stopped.Enqueue(a);
				}
			};
			ActivitySource.AddActivityListener(_listener);
			_root = Tests.StartActivity("test")!;
		}

		private ConcurrentQueue<Activity> Stopped { get; } = new();

		public Activity[] Ours => [.. Stopped.Where(a => a.TraceId == _root.TraceId)];

		public void Dispose()
		{
			_root.Dispose();
			_listener.Dispose();
		}
	}

	[Test]
	public async Task An_operation_is_a_span_named_for_its_module_and_tagged_without_the_id()
	{
		await using var host = (await Start()).Host;
		using var spans = new Spans();

		using var created = await Send(host, HttpMethod.Post, "/payments", """{"amount":10}""");
		using var shown = await Send(host, HttpMethod.Get, "/payments/4242");
		using var refunded = await Send(host, HttpMethod.Post, "/payments/4242/refund", "{}");

		var ours = spans.Ours;
		ours.Select(a => a.OperationName).Should().BeEquivalentTo("plumb.payments.create", "plumb.payments.show", "plumb.payments.refund");
		var show = ours.Single(a => a.OperationName == "plumb.payments.show");
		show.GetTagItem("plumb.module").Should().Be("payments");
		show.GetTagItem("plumb.entity").Should().Be("Payment");
		show.GetTagItem("plumb.operation").Should().Be("show");
		show.GetTagItem("plumb.outcome").Should().Be("ok");
		show.GetTagItem("http.response.status_code").Should().Be(200);
		ours.SelectMany(a => a.TagObjects).Select(t => $"{t.Value}").Should().NotContain(v => v.Contains("4242") || v.Contains('/'));
		show.Parent!.OperationName.Should().Be("Microsoft.AspNetCore.Hosting.HttpRequestIn");
	}

	[Test]
	public async Task A_refusal_is_the_outcome_of_the_span_and_a_server_error_is_its_status()
	{
		await using var host = (await Start()).Host;
		using var spans = new Spans();

		using var refused = await Send(host, HttpMethod.Post, "/payments", """{"amount":10}""", key: "k1");
		using var reused = await Send(host, HttpMethod.Post, "/payments", """{"amount":11}""", key: "k1");
		using var missing = await Send(host, HttpMethod.Get, "/nothing-here");

		var create = spans.Ours.Where(a => a.OperationName == "plumb.payments.create").ToArray();
		create.Select(a => a.GetTagItem("plumb.outcome")).Should().Equal("ok", "invalid");
		create.Select(a => a.Status).Should().OnlyContain(s => s == ActivityStatusCode.Unset);
		spans.Ours.Should().HaveCount(2);
	}

	[Test]
	public async Task A_throwing_operation_is_an_error_span_with_the_exception_type_and_no_message()
	{
		await using var host = (await Start()).Host;
		using var spans = new Spans();
		var gate = new TaskCompletionSource();
		gate.SetException(new InvalidOperationException("what the user typed"));
		host.Payments.Gate = gate;

		await FluentActions.Awaiting(() => Send(host, HttpMethod.Post, "/payments/1/refund", "{}")).Should().ThrowAsync<InvalidOperationException>();

		var span = spans.Ours.Single(a => a.OperationName == "plumb.payments.refund");
		(span.Status, span.GetTagItem("plumb.outcome"), span.GetTagItem("error.type")).Should().Be(
			(ActivityStatusCode.Error, "error", "System.InvalidOperationException")
		);
		span.TagObjects.Select(t => $"{t.Value}").Should().NotContain(v => v.Contains("what the user typed"));
	}

	[Test]
	public async Task The_outcome_names_what_the_status_means()
	{
		await using var host = (await Start()).Host;
		using var spans = new Spans();
		host.Memos.Race = true;

		using var conflict = await Send(host, HttpMethod.Put, "/memos/1", """{"text":"Changed"}""", ifMatch: "\"1\"");
		using var stale = await Send(host, HttpMethod.Put, "/memos/1", """{"text":"Changed"}""", ifMatch: "\"7\"");
		using var missing = await Send(host, HttpMethod.Get, "/memos/2");

		spans
			.Ours
			.Select(a => (a.OperationName, a.GetTagItem("plumb.outcome")))
			.Should()
			.BeEquivalentTo([("plumb.memos.update", (object?)"conflict"), ("plumb.memos.update", "conflict"), ("plumb.memos.show", "not_found")]);
	}

	private sealed class Measures : IDisposable
	{
		private readonly MeterListener _listener = new();

		public ConcurrentQueue<(string Instrument, double Value, Dictionary<string, object?> Tags)> Taken { get; } = new();

		public Measures()
		{
			_listener.InstrumentPublished = (instrument, listener) =>
			{
				if (instrument.Meter.Name == "Nullean.Plumb" && instrument.Name.StartsWith("plumb.operation", StringComparison.Ordinal))
					listener.EnableMeasurementEvents(instrument);
			};
			_listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Taken.Enqueue((i.Name, v, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
			_listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Taken.Enqueue((i.Name, v, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
			_listener.Start();
		}

		public void Dispose() => _listener.Dispose();
	}

	[Test]
	public async Task An_operation_counts_once_and_takes_a_duration_under_low_cardinality_tags()
	{
		await using var host = (await Start()).Host;
		using var measures = new Measures();

		using var one = await Send(host, HttpMethod.Get, "/tickets/987654321");
		using var two = await Send(host, HttpMethod.Post, "/payments/987654321/refund", "{}", key: "metrics-1");
		using var again = await Send(host, HttpMethod.Post, "/payments/987654321/refund", "{}", key: "metrics-1");

		var taken = measures.Taken.ToArray();
		taken.Select(t => t.Instrument).Distinct().Should().BeEquivalentTo("plumb.operations", "plumb.operation.duration");
		taken.Where(t => t.Instrument == "plumb.operations").Should().OnlyContain(t => t.Value == 1);
		taken.Where(t => t.Instrument == "plumb.operation.duration").Should().OnlyContain(t => t.Value >= 0).And.Contain(t => t.Value > 0);
		taken.SelectMany(t => t.Tags.Keys).Distinct().Should().BeEquivalentTo("plumb.module", "plumb.entity", "plumb.operation", "plumb.outcome");
		taken.SelectMany(t => t.Tags.Values).Select(v => $"{v}").Should().NotContain(v => v.Contains("987654321") || v.Contains("metrics-1"));
		taken.Count(t => t.Instrument == "plumb.operations" && Is(t.Tags, "payments", "refund", "ok")).Should().BeGreaterThanOrEqualTo(2);
	}

	private static bool Is(Dictionary<string, object?> tags, string module, string operation, string outcome) =>
		Equals(tags["plumb.module"], module) && Equals(tags["plumb.operation"], operation) && Equals(tags["plumb.outcome"], outcome);

	[Test]
	public async Task A_conflict_a_reused_key_a_replay_and_a_stale_version_are_logged_without_what_was_sent()
	{
		var (host, logs) = await Start();
		await using var _ = host;

		using var first = await Send(host, HttpMethod.Post, "/payments", """{"amount":10}""", key: "secret-key-1");
		using var replay = await Send(host, HttpMethod.Post, "/payments", """{"amount":10}""", key: "secret-key-1");
		using var reused = await Send(host, HttpMethod.Post, "/payments", """{"amount":11}""", key: "secret-key-1");
		host.Memos.Race = true;
		using var conflict = await Send(host, HttpMethod.Put, "/memos/1", """{"text":"private words"}""", ifMatch: "\"1\"");
		using var stale = await Send(host, HttpMethod.Put, "/memos/1", """{"text":"private words"}""", ifMatch: "\"7\"");

		(replay.StatusCode, reused.StatusCode, conflict.StatusCode, stale.StatusCode).Should().Be(
			(HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict, HttpStatusCode.PreconditionFailed)
		);
		var lines = logs.Lines.ToArray();
		lines.Should().Contain(l => l.Level == LogLevel.Information && l.Message == "payments create answered again from an Idempotency-Key.");
		lines.Should().Contain(l => l.Level == LogLevel.Information && l.Message.StartsWith("payments create refused with 422", StringComparison.Ordinal));
		lines.Should().Contain(l => l.Level == LogLevel.Information && l.Message.StartsWith("memos update refused with 409", StringComparison.Ordinal));
		lines.Should().Contain(l => l.Level == LogLevel.Information && l.Message.StartsWith("memos update refused with 412", StringComparison.Ordinal));
		lines.Select(l => l.Message).Should().NotContain(m => m.Contains("secret-key-1") || m.Contains("private words") || m.Contains("/memos"));
	}

	[Test]
	public async Task A_validate_route_that_refuses_is_logged_for_debugging_and_an_accepted_one_is_not()
	{
		var (host, logs) = await Start(validate: true);
		await using var _ = host;

		using var accepted = await Send(host, HttpMethod.Post, "/drafts/1/_validate", """{"title":"Second","revision":3}""");
		var before = logs.Lines.Count(l => l.Message.Contains("would be refused"));
		using var refused = await Send(host, HttpMethod.Post, "/drafts/1/_validate", """{"title":"","revision":3}""");

		(accepted.StatusCode, refused.StatusCode).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.BadRequest));
		before.Should().Be(0);
		logs.Lines.Should().ContainSingle(l => l.Level == LogLevel.Debug && l.Message == "drafts update.validate would be refused with 400.");
	}

	[Test]
	public async Task A_request_that_succeeds_logs_nothing()
	{
		var (host, logs) = await Start();
		await using var _ = host;

		using var shown = await Send(host, HttpMethod.Get, "/payments/1");
		using var created = await Send(host, HttpMethod.Post, "/payments", """{"amount":10}""");

		logs.Lines.Where(l => l.Message.StartsWith("payments", StringComparison.Ordinal)).Should().BeEmpty();
	}
}
