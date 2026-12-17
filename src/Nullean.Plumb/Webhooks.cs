using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>
/// How a provider signs the webhooks it sends: an HMAC-SHA256 of the raw body with a shared secret, compared in constant time. Make one
/// with <see cref="GitHub"/> (<c>X-Hub-Signature-256: sha256=…</c>, which many providers copy) or <see cref="Stripe"/>
/// (<c>Stripe-Signature: t=…,v1=…</c>, which also refuses a timestamp that is too old), and hand it to
/// <see cref="Webhooks.ReadWebhookAsync"/> or <see cref="Webhooks.RequireWebhook{TBuilder}"/>.
/// </summary>
public sealed class WebhookVerifier
{
	private readonly List<byte[]> _secrets = [];
	private readonly bool _timestamped;
	private readonly string _prefix;

	private WebhookVerifier(string header, string secret, bool timestamped, string prefix, TimeSpan tolerance)
	{
		Header = header;
		Tolerance = tolerance;
		_timestamped = timestamped;
		_prefix = prefix;
		_ = AlsoAccept(secret);
	}

	/// <summary>The header the signature is in.</summary>
	public string Header { get; }

	/// <summary>How far a timestamped signature may be from now, either way. Only a timestamped scheme has one.</summary>
	public TimeSpan Tolerance { get; }

	internal long MaxBytesAllowed { get; private set; } = 1_000_000;

	/// <summary>The signature is <c>sha256=&lt;hex&gt;</c> of the body, in <paramref name="header"/>.</summary>
	public static WebhookVerifier GitHub(string secret, string header = "X-Hub-Signature-256") => new(header, secret, false, "sha256=", TimeSpan.Zero);

	/// <summary>
	/// The signature is <c>t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c> of <c>"{t}.{body}"</c>, in <paramref name="header"/>, and <c>t</c> has to be within
	/// <paramref name="tolerance"/> (five minutes) of now, which is what stops a captured request being sent again later.
	/// </summary>
	public static WebhookVerifier Stripe(string secret, TimeSpan? tolerance = null, string header = "Stripe-Signature") =>
		new(header, secret, true, "v1=", tolerance ?? TimeSpan.FromMinutes(5));

	/// <summary>Another secret that is good too, so one can be replaced without a moment when deliveries fail.</summary>
	public WebhookVerifier AlsoAccept(string secret)
	{
		ArgumentException.ThrowIfNullOrEmpty(secret);
		_secrets.Add(Encoding.UTF8.GetBytes(secret));
		return this;
	}

	/// <summary>The most a body may hold, 1 MB unless said otherwise. More is a <c>413</c>, and nothing past it is read.</summary>
	public WebhookVerifier MaxBytes(long limit)
	{
		MaxBytesAllowed = limit;
		return this;
	}

	internal bool Verify(string? header, ReadOnlySpan<byte> body, DateTimeOffset now)
	{
		if (string.IsNullOrWhiteSpace(header))
			return false;
		if (!_timestamped)
			return AnySignature([header], null, body);

		string? stamp = null;
		var signatures = new List<string>();
		foreach (var part in header.Split(','))
		{
			var pair = part.Trim().Split('=', 2);
			if (pair.Length != 2)
				continue;
			if (pair[0] == "t")
				stamp = pair[1];
			else if (pair[0] == _prefix.TrimEnd('='))
				signatures.Add(pair[1]);
		}
		if (stamp is null || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
			return false;
		var sent = DateTimeOffset.FromUnixTimeSeconds(seconds);
		return (now - sent).Duration() <= Tolerance && AnySignature(signatures, stamp, body);
	}

	private bool AnySignature(IEnumerable<string> offered, string? stamp, ReadOnlySpan<byte> body)
	{
		var signed = stamp is null ? body.ToArray() : [.. Encoding.UTF8.GetBytes(stamp + "."), .. body.ToArray()];
		var matched = false;
		foreach (var raw in offered)
		{
			var text = raw.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase) && stamp is null ? raw[_prefix.Length..] : raw;
			byte[] given;
			try
			{
				given = Convert.FromHexString(text.Trim());
			}
			catch (FormatException)
			{
				continue;
			}
			// every secret is tried either way, so how long the check takes does not say which one it was
			foreach (var secret in _secrets)
				matched |= CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(secret, signed), given);
		}
		return matched;
	}
}

public static class Webhooks
{
	/// <summary>
	/// Reads the raw body of a webhook and checks its signature before anything parses it. When it is good, the bytes are returned and the
	/// body can still be read again (<c>ReadFromJsonAsync</c>, a bound parameter). When it is not, the answer is written (<c>401</c> for a
	/// signature that is missing, wrong or too old, <c>413</c> for a body over the limit) and this returns <c>null</c>.
	/// </summary>
	public static async Task<ReadOnlyMemory<byte>?> ReadWebhookAsync(this HttpContext context, WebhookVerifier verifier)
	{
		ArgumentNullException.ThrowIfNull(verifier);
		var request = context.Request;
		var limit = verifier.MaxBytesAllowed;
		if (request.ContentLength > limit)
		{
			await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status413PayloadTooLarge, "The body is too large.")).ConfigureAwait(false);
			return null;
		}
		request.EnableBuffering();
		using var buffer = new MemoryStream();
		var chunk = ArrayPool<byte>.Shared.Rent(8192);
		try
		{
			int read;
			while ((read = await request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
			{
				if (buffer.Length + read > limit)
				{
					await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status413PayloadTooLarge, "The body is too large.")).ConfigureAwait(false);
					return null;
				}
				buffer.Write(chunk, 0, read);
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(chunk);
		}
		request.Body.Position = 0;
		var body = buffer.ToArray();
		var time = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
		if (!verifier.Verify(request.Headers[verifier.Header].FirstOrDefault(), body, time.GetUtcNow()))
		{
			// one answer for every way it can be wrong: it says nothing about which part was
			await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status401Unauthorized, "The signature is not valid.")).ConfigureAwait(false);
			return null;
		}
		return body;
	}

	/// <summary>
	/// A filter for a route you map yourself (<c>f.Routes(...)</c> or an <c>IModule</c>): the body is checked first, and the handler only runs
	/// for a signed one. The body can still be bound by the handler.
	/// </summary>
	public static TBuilder RequireWebhook<TBuilder>(this TBuilder builder, WebhookVerifier verifier) where TBuilder : IEndpointConventionBuilder =>
		builder.AddEndpointFilter(async (context, next) =>
		{
			var http = context.HttpContext;
			return await http.ReadWebhookAsync(verifier).ConfigureAwait(false) is null ? Results.Empty : await next(context).ConfigureAwait(false);
		});
}
