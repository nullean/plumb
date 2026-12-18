using System.Net;
using Nullean.Plumb.Testing;

namespace PlumbNamespace.PlumbEntities;

/// <summary>The PlumbEntities slice through the whole app, in memory. Move it to the test project if you keep tests apart.</summary>
public class PlumbEntitiesTests
{
	[Test]
	public async Task A_PlumbEntity_without_a_name_is_refused_with_a_400_that_names_the_field()
	{
		await using var host = PlumbHost.ForApp<Program>();

		using var response = await host.SendAsync(HttpMethod.Post, "/plumb-route", json: """{"name":" "}""");
		var problem = await response.ReadProblemAsync(HttpStatusCode.BadRequest);

		_ = problem.ShouldHaveError("name", "A PlumbEntity needs a name.");
	}
}
