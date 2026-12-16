using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary><c>Nullean.Plumb.Testing</c> over the modules of this assembly, started the way an app's own tests start them.</summary>
public class TestingPackageTests
{
	private static Task<PlumbHost> Start() =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddHtml();
			},
			app => app.MapModules()
		);

	[Test]
	public async Task A_host_hands_out_the_typed_client_and_the_services_behind_it()
	{
		await using var host = await Start();
		var widgets = host.Typed((http, json) => new WidgetClient(http, json));

		var created = await widgets.CreateAsync(new Widget { Name = "Made in a test" });

		created.Name.Should().Be("Made in a test");
		host.Service<WidgetService>().Find(created.Id).Should().Be(created);
	}

	[Test]
	public async Task A_refused_call_is_asserted_on_by_status_and_by_field()
	{
		await using var host = await Start();
		var widgets = host.Typed((http, json) => new WidgetClient(http, json));

		var refused = await PlumbAssert.RefusedAsync(() => widgets.CreateAsync(new Widget()));

		_ = refused.ShouldHaveStatus(HttpStatusCode.BadRequest).ShouldHaveError("name", "A widget needs a name.");
		host.Service<WidgetService>().Calls.Should().Be(0);
	}

	[Test]
	public async Task The_problem_details_of_a_raw_request_are_read_and_asserted_on()
	{
		await using var host = await Start();

		using var response = await host.SendAsync(HttpMethod.Post, "/widgets", json: "{}");
		var problem = await response.ReadProblemAsync(HttpStatusCode.BadRequest);

		_ = problem.ShouldHaveError("name", "A widget needs a name.");
		problem.Title.Should().NotBeNullOrEmpty();
	}

	[Test]
	public async Task A_rejected_form_is_a_422_with_its_messages_by_field()
	{
		await using var host = await Start();

		var response = await host.PostFormAsync("/widgets", "/widgets/new", ("Name", ""), ("Quantity", "1"), ("Colour", "Red"));

		_ = response.ShouldBeRejected("name", "A widget needs a name.");
		response.Errors.Keys.Should().Equal("name");
		host.Service<WidgetService>().Calls.Should().Be(0);
	}

	[Test]
	public async Task A_form_that_goes_through_redirects()
	{
		await using var host = await Start();

		var response = await host.PostFormAsync("/widgets", "/widgets/new", ("Name", "Fine"), ("Quantity", "1"), ("Colour", "Red"));

		_ = response.ShouldRedirect("/widgets/2");
		host.Service<WidgetService>().Calls.Should().Be(1);
	}

	[Test]
	public async Task An_assertion_that_does_not_hold_fails_the_test()
	{
		await using var host = await Start();
		var widgets = host.Typed((http, json) => new WidgetClient(http, json));
		var refused = await PlumbAssert.RefusedAsync(() => widgets.CreateAsync(new Widget()));
		var form = await host.PostFormAsync("/widgets", "/widgets/new", ("Name", ""), ("Quantity", "1"), ("Colour", "Red"));
		var created = await widgets.CreateAsync(new Widget { Name = "Fine" });

		FluentActions.Invoking(() => refused.ShouldHaveStatus(HttpStatusCode.NotFound)).Should().Throw<PlumbTestException>();
		FluentActions.Invoking(() => refused.ShouldHaveError("quantity")).Should().Throw<PlumbTestException>();
		FluentActions.Invoking(() => refused.ShouldHaveError("name", "Another message.")).Should().Throw<PlumbTestException>();
		FluentActions.Invoking(() => form.ShouldRedirect()).Should().Throw<PlumbTestException>();
		FluentActions.Invoking(() => form.ShouldBeRejected("name", "Another message.")).Should().Throw<PlumbTestException>();
		await FluentActions.Awaiting(() => PlumbAssert.RefusedAsync(() => widgets.ShowAsync(created.Id))).Should().ThrowAsync<PlumbTestException>();
		using var ok = await host.SendAsync(HttpMethod.Get, "/widgets/1");
		await FluentActions.Awaiting(() => ok.ReadProblemAsync(HttpStatusCode.OK)).Should().ThrowAsync<PlumbTestException>();
	}
}
