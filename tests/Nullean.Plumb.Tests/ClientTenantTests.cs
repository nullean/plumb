using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A generated client of an app with tenants: the tenant is the <c>HttpClient</c>'s, however the app takes it.</summary>
public sealed class ClientTenantTests
{
	private static System.Text.Json.JsonSerializerOptions Json => TestJson.Default.Options;

	private static Task<PlumbHost> Start(Func<Microsoft.AspNetCore.Http.HttpContext, string?> resolve, bool path = false) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson().WithTenants(resolve);
		}, app =>
		{
			if (path)
			{
				_ = app.UseTenantPath();
				_ = app.UseRouting();
			}
			app.MapModules();
		});

	[Test]
	public async Task A_tenant_by_header_is_a_default_header_of_the_client()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));
		host.Client.DefaultRequestHeaders.Add("X-Tenant", "acme");

		var parchments = new ParchmentClient(host.Client, Json);
		var listed = await parchments.ListAsync();
		var made = await parchments.CreateAsync(new Parchment { Text = "mine" });

		listed.Select(p => p.Text).Should().Equal("Acme's");
		made.Tenant.Should().Be("acme");
	}

	[Test]
	public async Task A_tenant_by_path_is_in_the_clients_base_address()
	{
		await using var host = await Start(TenantFrom.PathPrefix(), path: true);
		host.Client.BaseAddress = new Uri(host.Client.BaseAddress!, "globex/");

		var parchments = new ParchmentClient(host.Client, Json);
		var listed = await parchments.ListAsync();
		var made = await parchments.CreateAsync(new Parchment { Text = "mine" });
		var found = await parchments.ShowAsync(made.Id);

		listed.Select(p => p.Text).Should().Equal("Globex's");
		made.Tenant.Should().Be("globex");
		found!.Text.Should().Be("mine");
	}

	[Test]
	public async Task A_client_without_a_tenant_is_refused_and_one_of_another_sees_none_of_it()
	{
		await using var host = await Start(TenantFrom.Header("X-Tenant"));
		var parchments = new ParchmentClient(host.Client, Json);

		var without = async () => await parchments.ListAsync();
		await without.Should().ThrowAsync<ModuleClientException>().Where(e => e.StatusCode == System.Net.HttpStatusCode.NotFound);

		host.Client.DefaultRequestHeaders.Add("X-Tenant", "globex");
		(await parchments.ShowAsync(1)).Should().BeNull();
		(await parchments.ShowAsync(2))!.Text.Should().Be("Globex's");
	}
}
