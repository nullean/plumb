using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Nullean.Plumb.Auth;

/// <summary>A user the app keeps itself. Nothing in it is shown to anyone but the user: the password is only ever its hash.</summary>
/// <param name="Id">Whatever the store makes it; it is the user's <c>sub</c> claim.</param>
/// <param name="Email">Lower case and trimmed.</param>
/// <param name="PasswordHash">What <c>PasswordHasher</c> made.</param>
/// <param name="EmailConfirmed">The user has followed the link sent to the address.</param>
/// <param name="SecurityStamp">Changes when the password does, which is what ends the sessions and the links that were issued before.</param>
/// <param name="FailedAttempts">Wrong passwords since the last right one.</param>
/// <param name="LockedUntil">No sign-in before this.</param>
public sealed record Account(
	string Id,
	string Email,
	string PasswordHash,
	bool EmailConfirmed,
	string SecurityStamp,
	int FailedAttempts = 0,
	DateTimeOffset? LockedUntil = null
);

/// <summary>Where the accounts are. The app implements it over its database; <c>o.InMemory()</c> is one for development and tests.</summary>
public interface IAccountStore
{
	ValueTask<Account?> FindByEmailAsync(string email, CancellationToken cancellation);

	ValueTask<Account?> FindByIdAsync(string id, CancellationToken cancellation);

	/// <summary>Adds it, and says false, adding nothing, when an account has that email already. It must be one atomic step: two sign-ups must not both win.</summary>
	ValueTask<bool> CreateAsync(Account account, CancellationToken cancellation);

	/// <summary>Replaces the account that has this id.</summary>
	ValueTask UpdateAsync(Account account, CancellationToken cancellation);
}

/// <summary>Accounts in memory, for development and tests. Nothing is kept past the process.</summary>
public sealed class InMemoryAccountStore : IAccountStore
{
	private readonly ConcurrentDictionary<string, Account> _byId = new();
	private readonly Lock _gate = new();

	public IReadOnlyCollection<Account> All => [.. _byId.Values];

	public ValueTask<Account?> FindByEmailAsync(string email, CancellationToken cancellation) => new(_byId.Values.FirstOrDefault(a => a.Email == email));

	public ValueTask<Account?> FindByIdAsync(string id, CancellationToken cancellation) => new(_byId.GetValueOrDefault(id));

	public ValueTask<bool> CreateAsync(Account account, CancellationToken cancellation)
	{
		lock (_gate)
		{
			if (_byId.Values.Any(a => a.Email == account.Email))
				return new(false);
			_byId[account.Id] = account;
			return new(true);
		}
	}

	public ValueTask UpdateAsync(Account account, CancellationToken cancellation)
	{
		_byId[account.Id] = account;
		return default;
	}
}

/// <summary>
/// Hashes passwords with PBKDF2 (HMAC-SHA256, 600,000 rounds, a salt of its own for each), written as <c>v1.rounds.salt.hash</c> so that the cost can go up later
/// and a hash made with fewer rounds is made again on the next sign-in.
/// </summary>
public static class PasswordHasher
{
	/// <summary>What OWASP asks of PBKDF2-HMAC-SHA256 today.</summary>
	public const int DefaultRounds = 600_000;

	private const int SaltBytes = 16;
	private const int HashBytes = 32;

	public static string Hash(string password, int rounds = DefaultRounds)
	{
		var salt = RandomNumberGenerator.GetBytes(SaltBytes);
		var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, HashBytes);
		return $"v1.{rounds}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
	}

	/// <summary>True when the password is the one that made <paramref name="stored"/>. Takes as long for a right password as for a wrong one.</summary>
	public static bool Verify(string password, string stored)
	{
		if (!TryParse(stored, out var rounds, out var salt, out var expected))
			return false;
		var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, expected.Length);
		return CryptographicOperations.FixedTimeEquals(actual, expected);
	}

	/// <summary>True when the hash was made with fewer rounds than <paramref name="rounds"/>.</summary>
	public static bool NeedsRehash(string stored, int rounds = DefaultRounds) => !TryParse(stored, out var made, out _, out _) || made < rounds;

	private static bool TryParse(string stored, out int rounds, out byte[] salt, out byte[] hash)
	{
		(rounds, salt, hash) = (0, [], []);
		var parts = stored.Split('.');
		if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out rounds) || rounds < 1)
			return false;
		try
		{
			(salt, hash) = (Convert.FromBase64String(parts[2]), Convert.FromBase64String(parts[3]));
		}
		catch (FormatException)
		{
			return false;
		}
		return salt.Length > 0 && hash.Length > 0;
	}
}

// links in a mail: a protected, time-limited note of whose it is and which stamp they had, so that using one (or changing the password) ends all that were sent before
internal sealed class AccountTokens(IDataProtectionProvider provider)
{
	public string Make(string purpose, Account account, TimeSpan lifetime) => Protector(purpose).Protect($"{account.Id}\n{account.SecurityStamp}", lifetime);

	/// <summary>The id and the stamp the link was made for, or null when it is not one of ours, has expired or was made for something else.</summary>
	public (string Id, string Stamp)? Read(string purpose, string token)
	{
		try
		{
			var parts = Protector(purpose).Unprotect(token).Split('\n');
			return parts.Length == 2 ? (parts[0], parts[1]) : null;
		}
		catch (CryptographicException)
		{
			return null;
		}
	}

	private ITimeLimitedDataProtector Protector(string purpose) =>
		provider.CreateProtector("Nullean.Plumb.Auth.Accounts." + purpose).ToTimeLimitedDataProtector();
}
