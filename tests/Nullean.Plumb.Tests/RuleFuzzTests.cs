using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Entities;
using Nullean.Entities.CsCheck;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>The recipe in docs/testing.md: values made from the entity's own type, held against the rules the module is declared with.</summary>
public sealed class RuleFuzzTests
{
	[Test]
	public async Task A_create_with_any_generated_widget_is_made_exactly_when_its_rules_hold_and_is_never_a_500()
	{
		await using var host = await PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson();
			},
			app => app.MapModules()
		);
		var made = 0;
		var refused = 0;

		await GenAuto.Of<Widget>(AutoMode.Mixed).SampleAsync(
			async widget =>
			{
				var errors = host.Service<ConstraintSet<Widget>>().Validate(widget, TimeProvider.System).Count(v => v.Severity == Severity.Error);
				using var response = await host.Client.PostAsJsonAsync("/widgets", widget, TestJson.Default.Widget);

				var seen = await response.Content.ReadAsStringAsync();
				((int)response.StatusCode).Should().BeLessThan(500);
				response
					.StatusCode
					.Should()
					.Be(
						errors == 0 ? HttpStatusCode.Created : HttpStatusCode.BadRequest,
						because: errors + " rule errors, sent " + System.Text.Json.JsonSerializer.Serialize(widget, TestJson.Default.Widget) + ", got " + seen
					);
				if (errors == 0)
					made++;
				else
					refused++;
			},
			iter: 150,
			threads: 1
		);

		(made > 0 && refused > 0).Should().BeTrue("the sample holds both kinds: " + made + " made, " + refused + " refused");
	}
}
