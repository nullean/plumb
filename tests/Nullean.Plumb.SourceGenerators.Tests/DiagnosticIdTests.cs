using System.Reflection;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;

namespace Nullean.Plumb.SourceGenerators.Tests;

public class DiagnosticIdTests
{
	// every descriptor of every generator, wherever it is declared
	internal static List<DiagnosticDescriptor> All() =>
		[
			.. new[]
			{
				typeof(PlumbGenerator).Assembly,
				typeof(Html.SourceGenerators.PlumbHtmlGenerator).Assembly,
				typeof(Assets.SourceGenerators.StaticFilesGenerator).Assembly
			}
				.SelectMany(a => a.GetTypes())
				.SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				.Where(f => f.FieldType == typeof(DiagnosticDescriptor))
				.Select(f => (DiagnosticDescriptor)f.GetValue(null)!)
		];

	[Test]
	public async Task No_two_diagnostics_share_an_id()
	{
		var shared = All()
			.GroupBy(d => d.Id)
			.Where(g => g.Count() > 1)
			.Select(g => $"{g.Key}: {string.Join(" / ", g.Select(d => d.Title.ToString()))}")
			.ToList();

		shared.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task Every_diagnostic_is_found()
	{
		All().Select(d => d.Id).Distinct().Count().Should().BeGreaterThanOrEqualTo(25);
		await Task.CompletedTask;
	}
}
