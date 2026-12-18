using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>
/// Where the answers to requests with an <c>Idempotency-Key</c> are kept. The app provides it, and decides how long a key lives. Keys are
/// already scoped to the user who sent them.
/// </summary>
public interface IIdempotencyStore
{
	/// <summary>
	/// Claims <paramref name="key"/> and returns null, or returns what already holds it. This has to be one atomic step: it is what stops two
	/// requests that arrive together from both running.
	/// </summary>
	ValueTask<IdempotencyEntry?> ClaimAsync(string key, string fingerprint, CancellationToken cancellation);

	/// <summary>Keeps the answer of the request that claimed <paramref name="key"/>.</summary>
	ValueTask CompleteAsync(string key, IdempotencyEntry entry, CancellationToken cancellation);

	/// <summary>Gives the key up: the request did not succeed, so the next one with it runs.</summary>
	ValueTask ReleaseAsync(string key, CancellationToken cancellation);
}

/// <summary>What a key was used for. <see cref="Answer"/> is null while the first request is still running.</summary>
public sealed record IdempotencyEntry(string Fingerprint, StoredAnswer? Answer);

/// <summary>A response as it was first given.</summary>
public sealed record StoredAnswer(int Status, IReadOnlyDictionary<string, string[]> Headers, ReadOnlyMemory<byte> Body);

internal static class Idempotency
{
	public const string Header = "Idempotency-Key";

	private const int LongestKey = 255;

	public static async Task Run<T>(HttpContext context, IRepresentation representation, Func<HttpContext, IRepresentation, Task> run) where T : class
	{
		if (!context.Request.Headers.TryGetValue(Header, out var sent))
		{
			await run(context, representation).ConfigureAwait(false);
			return;
		}

		Task Refuse(int status, string title, string? detail) => representation.WriteAsync(context, new Reply<T>.Failed(Problems.Of(status, title, detail)));

		if (sent.ToString() is not { Length: > 0 and <= LongestKey } given)
		{
			await Refuse(StatusCodes.Status400BadRequest, $"An {Header} is 1 to {LongestKey} characters.", null).ConfigureAwait(false);
			return;
		}

		var user = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? context.User.Identity?.Name ?? "";
		var tenant = Tenancy.Of(context) ?? "";
		var key = $"{tenant.Length}:{tenant}:{user.Length}:{user}:{given}";
		var fingerprint = await Fingerprint(context, representation).ConfigureAwait(false);
		var store = context.RequestServices.GetRequiredService<IIdempotencyStore>();

		if (await store.ClaimAsync(key, fingerprint, context.RequestAborted).ConfigureAwait(false) is { } held)
		{
			if (held.Fingerprint != fingerprint)
				await Refuse(StatusCodes.Status422UnprocessableEntity, $"That {Header} was used for another request.", "Send a new key.").ConfigureAwait(false);
			else if (held.Answer is not { } answer)
				await Refuse(StatusCodes.Status409Conflict, "That request is still running.", "Try again shortly.").ConfigureAwait(false);
			else
				await Replay(context, answer).ConfigureAwait(false);
			return;
		}

		await Keep(context, representation, run, store, key, fingerprint).ConfigureAwait(false);
	}

	// what makes a request the same request: a key sent again with anything else is a mistake, not a retry
	private static async Task<string> Fingerprint(HttpContext context, IRepresentation representation)
	{
		var request = context.Request;
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		var head = string.Join(
			'\n',
			request.Method,
			request.PathBase + request.Path,
			request.QueryString,
			request.ContentType,
			request.Headers.IfMatch.ToString(),
			$"{representation.Type}/{representation.Subtype}"
		);
		hash.AppendData(Encoding.UTF8.GetBytes(head + "\n"));

		// buffered by the handler, before anything read it
		request.Body.Position = 0;
		var block = new byte[8192];
		int read;
		while ((read = await request.Body.ReadAsync(block, context.RequestAborted).ConfigureAwait(false)) > 0)
			hash.AppendData(block, 0, read);
		request.Body.Position = 0;
		return Convert.ToHexString(hash.GetHashAndReset());
	}

	private static async Task Replay(HttpContext context, StoredAnswer answer)
	{
		context.Response.StatusCode = answer.Status;
		foreach (var (name, values) in answer.Headers)
			context.Response.Headers[name] = values;
		context.Response.Headers["Idempotency-Replayed"] = "true";
		if (answer.Body.Length > 0)
			await context.Response.Body.WriteAsync(answer.Body, context.RequestAborted).ConfigureAwait(false);
	}

	// runs the request with its response held back, so what is kept is what is sent
	private static async Task Keep(
		HttpContext context,
		IRepresentation representation,
		Func<HttpContext, IRepresentation, Task> run,
		IIdempotencyStore store,
		string key,
		string fingerprint
	)
	{
		var before = context.Response.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
		var body = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
		var aborted = context.RequestAborted;
		using var held = new MemoryStream();
		var ran = false;
		try
		{
			var holding = new StreamResponseBodyFeature(held);
			context.Features.Set<IHttpResponseBodyFeature>(holding);
			// a client that gives up is the one that will retry: finish, so the retry is answered rather than run again
			context.RequestAborted = CancellationToken.None;
			await run(context, representation).ConfigureAwait(false);
			await holding.CompleteAsync().ConfigureAwait(false);
			ran = true;
		}
		finally
		{
			context.Features.Set(body);
			context.RequestAborted = aborted;
			if (!ran)
				await store.ReleaseAsync(key, CancellationToken.None).ConfigureAwait(false);
		}

		var answer = held.ToArray();
		if (context.Response.StatusCode < StatusCodes.Status400BadRequest)
		{
			// only what this request added, and no cookies: those belong to the request that got them
			var headers = context
				.Response
				.Headers
				.Where(h => !h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) && (!before.TryGetValue(h.Key, out var was) || was != h.Value))
				.ToDictionary(h => h.Key, h => h.Value.Select(v => v!).ToArray(), StringComparer.OrdinalIgnoreCase);
			var entry = new IdempotencyEntry(fingerprint, new StoredAnswer(context.Response.StatusCode, headers, answer));
			await store.CompleteAsync(key, entry, CancellationToken.None).ConfigureAwait(false);
		}
		else
			await store.ReleaseAsync(key, CancellationToken.None).ConfigureAwait(false);

		if (answer.Length > 0)
			await context.Response.Body.WriteAsync(answer, aborted).ConfigureAwait(false);
	}
}
