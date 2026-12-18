using System.Globalization;

namespace Nullean.Plumb;

/// <summary>
/// Plausible values for <c>f.Seed(count, i =&gt; ...)</c>, made from the index alone: the same index is the same value on every run and every
/// machine, so a development database comes out the same each time. No randomness, no reflection and no package: for values generated from an
/// entity's rules, sample a CsCheck <c>Gen</c> with a seed made from the index.
/// </summary>
public static class Seed
{
	private static readonly string[] First =
	[
		"Ada",
		"Alan",
		"Grace",
		"Linus",
		"Margaret",
		"Dennis",
		"Barbara",
		"Edsger",
		"Katherine",
		"Tim",
		"Radia",
		"Donald",
		"Hedy",
		"Ken",
		"Frances",
		"Niklaus",
		"Sophie",
		"Guido",
		"Anita",
		"Bjarne"
	];

	private static readonly string[] Last =
	[
		"Lovelace",
		"Turing",
		"Hopper",
		"Torvalds",
		"Hamilton",
		"Ritchie",
		"Liskov",
		"Dijkstra",
		"Johnson",
		"Berners-Lee",
		"Perlman",
		"Knuth",
		"Lamarr",
		"Thompson",
		"Allen",
		"Wirth",
		"Wilson",
		"van Rossum",
		"Borg",
		"Stroustrup"
	];

	private static readonly string[] Words =
	[
		"amber",
		"river",
		"quiet",
		"signal",
		"harbour",
		"copper",
		"meadow",
		"lantern",
		"orbit",
		"velvet",
		"thunder",
		"paper",
		"window",
		"garden",
		"engine",
		"whisper",
		"marble",
		"summit",
		"ribbon",
		"compass",
		"ember",
		"canvas",
		"valley",
		"falcon",
		"mosaic",
		"tundra",
		"cipher",
		"lagoon",
		"beacon",
		"atlas"
	];

	/// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/> (both included) that is always the same for an index and a salt.</summary>
	public static int Number(int index, int min, int max, int salt = 0)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(max, min);
		var span = (ulong)((long)max - min + 1);
		return (int)(min + (long)(Mix(index, salt) % span));
	}

	/// <summary>The item at a place that depends on the index: the same index gives the same item, and the indexes spread over the list.</summary>
	public static T Pick<T>(IReadOnlyList<T> items, int index, int salt = 0)
	{
		ArgumentOutOfRangeException.ThrowIfZero(items.Count);
		return items[Number(index, 0, items.Count - 1, salt)];
	}

	/// <summary>A person's name: <c>Ada Lovelace</c>.</summary>
	public static string Name(int index) => $"{Pick(First, index, 1)} {Pick(Last, index, 2)}";

	/// <summary>An address nobody owns (<c>example.com</c> is kept for it), unique for each index: <c>ada.lovelace.17@example.com</c>.</summary>
	public static string Email(int index) =>
		$"{Pick(First, index, 1)}.{Pick(Last, index, 2)}.{index.ToString(CultureInfo.InvariantCulture)}@example.com".ToLowerInvariant().Replace(' ', '-');

	/// <summary>Some lower-case words, <paramref name="count"/> of them: <c>amber river quiet</c>.</summary>
	public static string Text(int index, int count = 3) => string.Join(' ', Enumerable.Range(0, count).Select(i => Pick(Words, index, 10 + i)));

	/// <summary>A moment between two others, to the second, in UTC.</summary>
	public static DateTimeOffset Moment(int index, DateTimeOffset from, DateTimeOffset to, int salt = 0)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(to, from);
		var seconds = (long)(to - from).TotalSeconds;
		return from.AddSeconds((long)(Mix(index, salt) % (ulong)(seconds + 1)));
	}

	// splitmix64: the same two numbers always make the same one, and nearby indexes make unrelated ones
	private static ulong Mix(int index, int salt)
	{
		ulong first = unchecked((uint)index);
		ulong second = unchecked((uint)salt);
		var z = first + (0x9E3779B97F4A7C15UL * (1UL + second));
		z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
		z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
		return z ^ (z >> 31);
	}
}
