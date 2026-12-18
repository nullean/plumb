using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

public sealed partial class SeedValuesTests
{
	[GeneratedRegex(@"^[a-z\-]+\.[a-z\-]+\.\d+@example\.com$")]
	private static partial Regex Address();

	[Test]
	public async Task The_same_index_is_the_same_value_every_time_and_these_are_known_ones()
	{
		await Task.CompletedTask;

		Seed.Name(0).Should().Be(Seed.Name(0));
		Seed.Email(5).Should().Be(Seed.Email(5));
		Seed.Number(3, 10, 20).Should().Be(Seed.Number(3, 10, 20));
		// a value pinned, so a change to the mixing (which changes everybody's development data) is a decision
		Seed.Name(0).Should().Be("Ada Stroustrup");
		Seed.Email(17).Should().MatchRegex(Address());
	}

	[Test]
	public async Task A_number_is_always_in_its_range_and_reaches_both_ends()
	{
		await Task.CompletedTask;

		Gen.Select(Gen.Int[0, 100_000], Gen.Int[-50, 50], Gen.Int[0, 30]).Sample((index, min, span) =>
		{
			var value = Seed.Number(index, min, min + span);
			value.Should().BeInRange(min, min + span);
		});
		var seen = Enumerable.Range(0, 2000).Select(i => Seed.Number(i, 1, 6)).Distinct().Order().ToArray();
		seen.Should().Equal(1, 2, 3, 4, 5, 6);
		Seed.Number(7, 4, 4).Should().Be(4);
		Seed.Number(int.MaxValue, int.MinValue, int.MaxValue).Should().BeInRange(int.MinValue, int.MaxValue);
	}

	[Test]
	public async Task Every_email_is_unique_for_its_index_and_well_formed()
	{
		await Task.CompletedTask;

		Gen.Int[0, 1_000_000].Sample(index => Seed.Email(index).Should().MatchRegex(Address()));
		Enumerable.Range(0, 5000).Select(Seed.Email).Distinct().Should().HaveCount(5000);
	}

	[Test]
	public async Task A_moment_stays_between_its_ends()
	{
		await Task.CompletedTask;
		var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var to = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);

		Gen.Int[0, 1_000_000].Sample(index => Seed.Moment(index, from, to).Should().BeOnOrAfter(from).And.BeOnOrBefore(to));
		Seed.Moment(1, from, from).Should().Be(from);
	}

	[Test]
	public async Task Text_has_the_words_asked_for_and_the_bad_arguments_throw()
	{
		await Task.CompletedTask;

		Seed.Text(4, 5).Split(' ').Should().HaveCount(5);
		var emptyPick = () => Seed.Pick(Array.Empty<string>(), 0);
		var backwards = () => Seed.Number(0, 5, 1);
		emptyPick.Should().Throw<ArgumentOutOfRangeException>();
		backwards.Should().Throw<ArgumentOutOfRangeException>();
	}
}
