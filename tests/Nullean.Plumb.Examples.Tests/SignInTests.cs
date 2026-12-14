using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using Jot.Web;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>The example app with a GitHub OAuth app configured, and GitHub stubbed.</summary>
public class SignInTests
{
	private sealed class GitHub : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var body = request.RequestUri!.AbsolutePath.EndsWith("access_token", StringComparison.Ordinal)
				? """{"access_token":"t","token_type":"bearer"}"""
				: """{"id":7,"login":"octo","name":"Octo Cat"}""";
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
		}
	}

	[Test]
	public async Task A_signed_in_page_has_the_name_and_a_sign_out_button()
	{
		await using var factory = new WebApplicationFactory<WebMarker>().WithWebHostBuilder(host =>
		{
			_ = host.UseSetting("GitHub:ClientId", "id").UseSetting("GitHub:ClientSecret", "secret");
			_ = host.ConfigureTestServices(s => s.PostConfigure<OAuthOptions>("github", o => o.Backchannel = new HttpClient(new GitHub())));
		});
		using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });

		using var challenge = await client.GetAsync("/login?returnUrl=%2Fnotes");
		var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();
		using var back = await client.GetAsync($"/signin-github?code=c&state={Uri.EscapeDataString(state)}");
		using var request = new HttpRequestMessage(HttpMethod.Get, back.Headers.Location);
		request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/html"));
		using var page = await client.SendAsync(request);
		var html = await page.Content.ReadAsStringAsync();

		page.StatusCode.Should().Be(HttpStatusCode.OK);
		html.Should().Contain("Octo Cat").And.Contain("action=\"/logout\"").And.EndWith("</html>\n");
	}
}
