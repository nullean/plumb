using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Nullean.Plumb;

namespace Club.Web;

/// <summary>The members, in memory, 200 of them made up at start.</summary>
public sealed class MemberStore
{
	private const int PageSize = 25;

	private static readonly string[] First =
	[
		"Ada",
		"Bea",
		"Cleo",
		"Dara",
		"Elif",
		"Femi",
		"Gus",
		"Hana",
		"Ivo",
		"Juno",
		"Kai",
		"Lior",
		"Mina",
		"Noor",
		"Otis",
		"Pia",
		"Quin",
		"Rhea",
		"Sol",
		"Teo"
	];

	private static readonly string[] Last = ["Berg", "Cole", "Diaz", "Egan", "Faro", "Gill", "Hale", "Ito", "Jansen", "Khan"];

	private readonly ConcurrentDictionary<int, Member> _members = new(Enumerable.Range(1, 200).Select(i => new KeyValuePair<int, Member>(i, Seed(i))));

	private readonly ConcurrentDictionary<int, byte[]> _passwords = new();
	private int _last = 200;

	private static Member Seed(int i)
	{
		var (first, last) = (First[i % First.Length], Last[i / First.Length % Last.Length]);
		return new Member
		{
			Id = i,
			Name = $"{first} {last}",
			Nickname = $"{first}-{last}-{i}".ToLowerInvariant(),
			Email = $"{first}.{i}@example.test".ToLowerInvariant(),
			Joined = new DateOnly(2020, 1, 1).AddDays(i * 7),
			Experience = i % 11,
		};
	}

	/// <summary>The cursor is the last id of the page before, so removing a member moves no one to another page.</summary>
	public Paged<Member> Page(MemberSearch search)
	{
		_ = int.TryParse(search.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var after);
		var matches = _members
			.Values
			.Where(m => m.Id > after && (!search.Suspended || m.Suspended) && Matches(m, search.Name))
			.OrderBy(m => m.Id)
			.Take(PageSize + 1)
			.ToArray();
		return matches.Length > PageSize
			? new Paged<Member>(matches[..PageSize], matches[PageSize - 1].Id.ToString(CultureInfo.InvariantCulture))
			: new Paged<Member>(matches);
	}

	private static bool Matches(Member member, string? q) =>
		string.IsNullOrWhiteSpace(q) || member.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || member.Nickname.Contains(
			q,
			StringComparison.OrdinalIgnoreCase
		);

	public Member? Find(int id) => _members.GetValueOrDefault(id);

	public Member Add(Member member)
	{
		var added = member with { Id = Interlocked.Increment(ref _last) };
		_members[added.Id] = added;
		return added;
	}

	public Member Replace(int id, Member member) => _members[id] = member;

	public bool Remove(int id) => _members.TryRemove(id, out _);

	public Member Suspend(int id) => _members[id] = _members[id] with { Suspended = true };

	public Member Restore(int id) => _members[id] = _members[id] with { Suspended = false };

	public void SetPassword(int id, string password)
	{
		var salt = RandomNumberGenerator.GetBytes(16);
		_passwords[id] = [.. salt, .. Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32)];
	}

	public bool HasPassword(int id) => _passwords.ContainsKey(id);
}
