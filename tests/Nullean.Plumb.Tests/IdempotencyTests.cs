using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class IdempotencyTests
{
	private const string Ten = """{"amount":10}""";

	private static async Task<HttpResponseMessage> Send(
		Host host,
		string path,
		string? key,
		string body = Ten,
		string? user = null,
		CancellationToken cancellation = default
	)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, path);
		request.Headers.Accept.ParseAdd("application/json");
		if (key is not null)
			request.Headers.Add("Idempotency-Key", key);
		if (user is not null)
			request.Headers.Add("X-User", user);
		request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
		return await host.Client.SendAsync(request, cancellation);
	}

	[Test]
	public async Task The_same_key_again_is_answered_as_the_first_time()
	{
		await using var host = await Host.Start();

		using var first = await Send(host, "/payments", "k1");
		using var again = await Send(host, "/payments", "k1");

		host.Payments.Created.Should().Be(1);
		(again.StatusCode, again.Headers.Location).Should().Be((HttpStatusCode.Created, first.Headers.Location));
		(await again.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync()).And.Contain("\"amount\":10");
		again.Content.Headers.ContentType.Should().Be(first.Content.Headers.ContentType);
		again.Headers.Contains("Idempotency-Replayed").Should().BeTrue();
		first.Headers.Contains("Idempotency-Replayed").Should().BeFalse();
	}

	[Test]
	public async Task Without_a_key_and_without_the_opt_in_every_request_runs()
	{
		await using var host = await Host.Start();

		using var one = await Send(host, "/payments", null);
		using var two = await Send(host, "/payments", null);
		using var ping = await Send(host, "/payments/1/ping", "k1", "{}");

		host.Payments.Created.Should().Be(2);
		host.Idempotency.Keys.Should().BeEmpty();
	}

	[Test]
	public async Task A_key_used_for_another_request_is_refused()
	{
		await using var host = await Host.Start();

		using var first = await Send(host, "/payments", "k1");
		using var other = await Send(host, "/payments", "k1", """{"amount":11}""");
		using var elsewhere = await Send(host, "/payments/1/refund", "k1");

		(other.StatusCode, elsewhere.StatusCode).Should().Be((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity));
		(host.Payments.Created, host.Payments.Refunds).Should().Be((1, 0));
	}

	[Test]
	public async Task A_key_is_the_users_own()
	{
		await using var host = await Host.Start();

		using var ada = await Send(host, "/payments", "k1", user: "ada");
		using var bob = await Send(host, "/payments", "k1", user: "bob");

		host.Payments.Created.Should().Be(2);
		bob.Headers.Contains("Idempotency-Replayed").Should().BeFalse();
	}

	[Test]
	public async Task A_refusal_gives_the_key_up()
	{
		await using var host = await Host.Start();
		host.Payments.Fail = true;

		using var refused = await Send(host, "/payments", "k1");
		host.Payments.Fail = false;
		using var retried = await Send(host, "/payments", "k1");

		(refused.StatusCode, retried.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.Created));
		host.Payments.Created.Should().Be(1);
	}

	[Test]
	public async Task A_retry_while_the_first_still_runs_is_told_so_and_a_client_that_gave_up_does_not_stop_it()
	{
		await using var host = await Host.Start();
		host.Payments.Gate = new TaskCompletionSource();
		using var giveUp = new CancellationTokenSource();

		var first = Send(host, "/payments/1/refund", "k1", "{}", cancellation: giveUp.Token);
		await host.Payments.Entered.Task;
		using var during = await Send(host, "/payments/1/refund", "k1", "{}");
		await giveUp.CancelAsync();
		host.Payments.Gate.SetResult();
		await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
		var after = await Send(host, "/payments/1/refund", "k1", "{}");
		// the server finishes the first one, however late
		for (var i = 0; i < 100 && after.StatusCode == HttpStatusCode.Conflict; i++)
		{
			await Task.Delay(20);
			after.Dispose();
			after = await Send(host, "/payments/1/refund", "k1", "{}");
		}

		during.StatusCode.Should().Be(HttpStatusCode.Conflict);
		// a replay, so the answer is the first request's: it was not abandoned and then run again
		(after.StatusCode, after.Headers.Contains("Idempotency-Replayed")).Should().Be((HttpStatusCode.NoContent, true));
		host.Payments.Refunds.Should().Be(1);
		after.Dispose();
	}

	[Test]
	public async Task A_module_that_honours_keys_needs_somewhere_to_keep_them() =>
		(await FluentActions.Awaiting(() => Host.Start(idempotency: false)).Should().ThrowAsync<InvalidOperationException>()).WithMessage(
			"*no IIdempotencyStore*"
		);

	[Test]
	public async Task A_key_that_is_too_long_is_refused()
	{
		await using var host = await Host.Start();

		using var response = await Send(host, "/payments", new string('k', 256));

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		host.Payments.Created.Should().Be(0);
	}
}
