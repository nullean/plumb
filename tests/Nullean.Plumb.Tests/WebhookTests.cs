using System.Net;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Tests;

/// <summary>A signed webhook is read once, checked in constant time, and only then handed to the handler.</summary>
public sealed class WebhookTests
{
	private const string Secret = "whsec_test";
	private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

	private sealed class Clock : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => Now;
	}

	private static async Task<(WebApplication App, HttpClient Client)> Start(WebhookVerifier? github = null, WebhookVerifier? stripe = null)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Services.AddSingleton<TimeProvider>(new Clock());
		var app = builder.Build();
		var gh = github ?? WebhookVerifier.GitHub(Secret);
		var st = stripe ?? WebhookVerifier.Stripe(Secret);
		_ = app.MapPost("/hooks/github", async (HttpRequest request) => Results.Text(await new StreamReader(request.Body).ReadToEndAsync())).RequireWebhook(gh);
		_ = app.MapPost("/hooks/stripe", async (HttpRequest request) => Results.Text(await new StreamReader(request.Body).ReadToEndAsync())).RequireWebhook(st);
		_ = app.MapPost(
			"/hooks/manual",
			async (HttpContext context) => await context.ReadWebhookAsync(gh) is { } body ? Results.Text($"{body.Length} bytes") : Results.Empty
		);
		await app.StartAsync();
		return (app, app.GetTestClient());
	}

	private static string Sign(string secret, string payload) =>
		Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));

	private static async Task<HttpResponseMessage> Post(HttpClient client, string path, string body, string? header = null, string? value = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
		if (header is not null)
			request.Headers.Add(header, value);
		return await client.SendAsync(request);
	}

	private static string Stamp(DateTimeOffset at) => at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

	[Test]
	public async Task A_signed_body_reaches_the_handler_and_can_still_be_read_there()
	{
		var (app, client) = await Start();
		await using var _ = app;

		using var response = await Post(client, "/hooks/github", "{\"a\":1}", "X-Hub-Signature-256", "sha256=" + Sign(Secret, "{\"a\":1}"));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		(await response.Content.ReadAsStringAsync()).Should().Be("{\"a\":1}");
	}

	[Test]
	[Arguments(null)]
	[Arguments("")]
	[Arguments("sha256=")]
	[Arguments("sha256=zz")]
	[Arguments("sha1=abcd")]
	public async Task A_missing_or_malformed_signature_is_refused_the_same_way(string? signature)
	{
		var (app, client) = await Start();
		await using var _ = app;

		using var response = await Post(client, "/hooks/github", "{}", signature is null ? null : "X-Hub-Signature-256", signature);

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
		(await response.Content.ReadAsStringAsync()).Should().Contain("The signature is not valid.");
	}

	[Test]
	public async Task A_signature_over_another_body_or_by_another_secret_is_refused()
	{
		var (app, client) = await Start();
		await using var _ = app;

		using var tampered = await Post(client, "/hooks/github", "{\"a\":2}", "X-Hub-Signature-256", "sha256=" + Sign(Secret, "{\"a\":1}"));
		using var wrong = await Post(client, "/hooks/github", "{}", "X-Hub-Signature-256", "sha256=" + Sign("other", "{}"));

		(tampered.StatusCode, wrong.StatusCode).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized));
	}

	[Test]
	public async Task A_secret_being_replaced_has_both_accepted()
	{
		var (app, client) = await Start(github: WebhookVerifier.GitHub("new").AlsoAccept("old"));
		await using var _ = app;

		using var old = await Post(client, "/hooks/github", "{}", "X-Hub-Signature-256", "sha256=" + Sign("old", "{}"));
		using var current = await Post(client, "/hooks/github", "{}", "X-Hub-Signature-256", "sha256=" + Sign("new", "{}"));
		using var neither = await Post(client, "/hooks/github", "{}", "X-Hub-Signature-256", "sha256=" + Sign("third", "{}"));

		(old.StatusCode, current.StatusCode, neither.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Unauthorized));
	}

	[Test]
	public async Task A_stripe_style_signature_signs_the_timestamp_with_the_body_and_has_a_window()
	{
		var (app, client) = await Start();
		await using var _ = app;

		string Header(DateTimeOffset at, string body) => $"t={Stamp(at)},v1={Sign(Secret, $"{Stamp(at)}.{body}")}";

		using var fresh = await Post(client, "/hooks/stripe", "{}", "Stripe-Signature", Header(Now.AddMinutes(-4), "{}"));
		using var old = await Post(client, "/hooks/stripe", "{}", "Stripe-Signature", Header(Now.AddMinutes(-6), "{}"));
		using var future = await Post(client, "/hooks/stripe", "{}", "Stripe-Signature", Header(Now.AddMinutes(6), "{}"));
		using var moved = await Post(
			client,
			"/hooks/stripe",
			"{}",
			"Stripe-Signature",
			$"t={Stamp(Now)},v1={Sign(Secret, $"{Stamp(Now.AddMinutes(-1))}.{{}}")}"
		);
		using var several = await Post(client, "/hooks/stripe", "{}", "Stripe-Signature", $"t={Stamp(Now)},v1=00,v1={Sign(Secret, $"{Stamp(Now)}.{{}}")}");
		using var none = await Post(client, "/hooks/stripe", "{}", "Stripe-Signature", $"v1={Sign(Secret, "{}")}");

		new[] { fresh, old, future, moved, several, none }.Select(r => (int)r.StatusCode).Should().Equal(200, 401, 401, 401, 200, 401);
	}

	[Test]
	public async Task A_body_over_the_limit_is_a_413_whether_or_not_it_says_how_long_it_is()
	{
		var (app, client) = await Start(github: WebhookVerifier.GitHub(Secret).MaxBytes(10));
		await using var _ = app;
		var body = new string('x', 11);

		using var known = await Post(client, "/hooks/manual", body, "X-Hub-Signature-256", "sha256=" + Sign(Secret, body));
		using var request = new HttpRequestMessage(HttpMethod.Post, "/hooks/manual")
		{
			Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(body)))
		};
		request.Headers.Add("X-Hub-Signature-256", "sha256=" + Sign(Secret, body));
		request.Headers.TransferEncodingChunked = true;
		using var chunked = await client.SendAsync(request);

		(known.StatusCode, chunked.StatusCode).Should().Be((HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.RequestEntityTooLarge));
	}

	[Test]
	public async Task The_handler_can_read_the_checked_bytes_itself()
	{
		var (app, client) = await Start();
		await using var _ = app;

		using var response = await Post(client, "/hooks/manual", "héllo", "X-Hub-Signature-256", "sha256=" + Sign(Secret, "héllo"));

		(await response.Content.ReadAsStringAsync()).Should().Be($"{Encoding.UTF8.GetByteCount("héllo")} bytes");
	}

	[Test]
	public async Task Any_body_signed_with_the_secret_passes_and_changing_a_byte_of_it_or_of_the_signature_fails()
	{
		var (app, client) = await Start();
		await using var _ = app;
		var failures = new List<string>();
		var scenario = Gen.Select(Gen.String["abcxyz {}\":,0123456789\n"], Gen.Int[0, 63], Gen.Bool);
		foreach (var (body, at, bodySide) in Enumerable.Range(0, 40).Select(_ => scenario.Single()))
		{
			var signature = Sign(Secret, body);
			using var good = await Post(client, "/hooks/github", body, "X-Hub-Signature-256", "sha256=" + signature);
			if (good.StatusCode != HttpStatusCode.OK)
				failures.Add($"valid refused: {body}");

			var flipped = bodySide && body.Length > 0
				? (body[..(at % body.Length)] + (body[at % body.Length] == 'q' ? 'r' : 'q') + body[(at % body.Length + 1)..], signature)
				: (body, signature[..at] + (signature[at] == '0' ? '1' : '0') + signature[(at + 1)..]);
			using var bad = await Post(client, "/hooks/github", flipped.Item1, "X-Hub-Signature-256", "sha256=" + flipped.Item2);
			if (bad.StatusCode != HttpStatusCode.Unauthorized)
				failures.Add($"tampered accepted: {flipped.Item1} / {flipped.Item2}");
		}

		failures.Should().BeEmpty();
	}
}
