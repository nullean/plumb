using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nullean.Plumb.Auth;

/// <summary>What is kept of an API key: never the secret, only a hash of it.</summary>
public sealed record StoredApiKey(
	string Id,
	string Owner,
	string Name,
	string Hash,
	IReadOnlyList<string> Scopes,
	DateTimeOffset Created,
	DateTimeOffset? Expires
)
{
	public DateTimeOffset? LastUsed { get; init; }

	public bool Revoked { get; init; }
}

/// <summary>Where the keys are kept: the app's database. <see cref="InMemoryApiKeyRecords"/> is one for tests and development.</summary>
public interface IApiKeyRecords
{
	ValueTask Add(StoredApiKey key, CancellationToken cancellationToken);

	ValueTask<StoredApiKey?> FindByHash(string hash, CancellationToken cancellationToken);

	/// <summary>Every key of one owner, revoked ones too.</summary>
	ValueTask<IReadOnlyList<StoredApiKey>> ListFor(string owner, CancellationToken cancellationToken);

	/// <summary>Marks the key revoked; false when the owner has no such key.</summary>
	ValueTask<bool> Revoke(string owner, string id, CancellationToken cancellationToken);

	ValueTask Touch(string id, DateTimeOffset used, CancellationToken cancellationToken);
}

/// <summary>
/// A key as a module shows it, and as one is asked for: send <c>name</c>, <c>scopes</c> and an optional <c>expires</c> to create one. <c>Secret</c> is in the
/// answer to the create and nowhere else, ever: it is not kept, so it cannot be shown again.
/// </summary>
public sealed record ApiKeyInfo
{
	public string Id { get; init; } = "";

	public string Name { get; init; } = "";

	public IReadOnlyList<string> Scopes { get; init; } = [];

	public DateTimeOffset Created { get; init; }

	public DateTimeOffset? LastUsed { get; init; }

	public DateTimeOffset? Expires { get; init; }

	public bool Revoked { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Secret { get; init; }
}

/// <summary>
/// Makes, lists and revokes the API keys of a user: the service behind a module over <see cref="ApiKeyInfo"/>. A secret is 256 random bits, shown once
/// by <see cref="Create"/> and kept only as a SHA-256 hash (it has the entropy a slow hash exists to add).
/// </summary>
public sealed class ApiKeyManager(IApiKeyRecords records, TimeProvider time)
{
	/// <summary>Every secret starts with this, so a leaked one is easy to find in a scan.</summary>
	public const string Prefix = "plk_";

	public async ValueTask<ApiKeyInfo> Create(
		string owner,
		string name,
		IReadOnlyList<string> scopes,
		DateTimeOffset? expires,
		CancellationToken cancellation = default
	)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(owner);
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		if (scopes.Any(s => string.IsNullOrWhiteSpace(s) || s.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))))
			throw new ArgumentException("A scope is one word with no spaces.", nameof(scopes));
		var now = time.GetUtcNow();
		if (expires is { } when && when <= now)
			throw new ArgumentException("A key that has already run out cannot be made.", nameof(expires));
		var secret = Prefix + Base64Url(RandomNumberGenerator.GetBytes(32));
		var key = new StoredApiKey(Guid.NewGuid().ToString("N"), owner, name.Trim(), Hash(secret), [.. scopes.Distinct(StringComparer.Ordinal)], now, expires);
		await records.Add(key, cancellation).ConfigureAwait(false);
		return Info(key) with { Secret = secret };
	}

	public async ValueTask<IReadOnlyList<ApiKeyInfo>> List(string owner, CancellationToken cancellation = default) =>
		[.. (await records.ListFor(owner, cancellation).ConfigureAwait(false)).OrderBy(k => k.Created).Select(Info)];

	/// <summary>False when the owner has no such key. Revoking twice is the same as once.</summary>
	public ValueTask<bool> Revoke(string owner, string id, CancellationToken cancellation = default) => records.Revoke(owner, id, cancellation);

	/// <summary>The hash a secret is kept as.</summary>
	public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

	private static ApiKeyInfo Info(StoredApiKey key) =>
		new()
		{
			Id = key.Id,
			Name = key.Name,
			Scopes = key.Scopes,
			Created = key.Created,
			LastUsed = key.LastUsed,
			Expires = key.Expires,
			Revoked = key.Revoked
		};

	private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// The <see cref="IApiKeyStore"/> for keys made by <see cref="ApiKeyManager"/>: a revoked or expired key is not one, a key signs the request in as its
/// owner with a <c>scope</c> claim for each scope it was given (so <c>RequireScope</c> limits it), and <c>LastUsed</c> is stamped, at most once a minute
/// for a key so that a busy client does not write on every request.
/// </summary>
internal sealed class ManagedApiKeyStore(IApiKeyRecords records, TimeProvider time) : IApiKeyStore
{
	private static readonly TimeSpan Stamp = TimeSpan.FromMinutes(1);

	public async ValueTask<ApiKeyOwner?> Find(string key, CancellationToken cancellationToken)
	{
		if (
			!key.StartsWith(ApiKeyManager.Prefix, StringComparison.Ordinal) ||
			await records.FindByHash(ApiKeyManager.Hash(key), cancellationToken).ConfigureAwait(false) is not { } found
		)
			return null;
		var now = time.GetUtcNow();
		if (found.Revoked || (found.Expires is { } expires && expires <= now))
			return null;
		if (found.LastUsed is not { } last || now - last >= Stamp)
			await records.Touch(found.Id, now, cancellationToken).ConfigureAwait(false);
		return new ApiKeyOwner(found.Owner) { Claims = [.. found.Scopes.Select(s => new Claim("scope", s))] };
	}
}

/// <summary>Keys in memory: for tests and development. Lost when the app stops.</summary>
public sealed class InMemoryApiKeyRecords : IApiKeyRecords
{
	private readonly ConcurrentDictionary<string, StoredApiKey> _keys = new();

	public ValueTask Add(StoredApiKey key, CancellationToken cancellationToken)
	{
		_keys[key.Id] = key;
		return ValueTask.CompletedTask;
	}

	public ValueTask<StoredApiKey?> FindByHash(string hash, CancellationToken cancellationToken) =>
		ValueTask.FromResult(_keys.Values.FirstOrDefault(k => ApiKeys.Matches(hash, k.Hash)));

	public ValueTask<IReadOnlyList<StoredApiKey>> ListFor(string owner, CancellationToken cancellationToken) =>
		ValueTask.FromResult<IReadOnlyList<StoredApiKey>>([.. _keys.Values.Where(k => k.Owner == owner)]);

	public ValueTask<bool> Revoke(string owner, string id, CancellationToken cancellationToken)
	{
		if (!_keys.TryGetValue(id, out var key) || key.Owner != owner)
			return ValueTask.FromResult(false);
		_keys[id] = key with { Revoked = true };
		return ValueTask.FromResult(true);
	}

	public ValueTask Touch(string id, DateTimeOffset used, CancellationToken cancellationToken)
	{
		if (_keys.TryGetValue(id, out var key))
			_keys[id] = key with { LastUsed = used };
		return ValueTask.CompletedTask;
	}
}

public static class ManagedApiKeyExtensions
{
	/// <summary>
	/// Keys users make for themselves: registers the <see cref="ApiKeyManager"/> and the <see cref="IApiKeyStore"/> that checks them against
	/// <typeparamref name="TRecords"/>, the app's own <see cref="IApiKeyRecords"/>. Use it with <c>auth.ApiKey()</c>.
	/// </summary>
	public static IServiceCollection AddManagedApiKeys<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRecords>(
		this IServiceCollection services
	) where TRecords : class, IApiKeyRecords
	{
		services.TryAddSingleton<IApiKeyRecords, TRecords>();
		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<ApiKeyManager>();
		services.TryAddSingleton<IApiKeyStore, ManagedApiKeyStore>();
		return services;
	}
}
