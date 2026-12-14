using System.Net;
using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb.Tests;

public class ForwardTests
{
	// the other service, on a real socket: it says what it was sent
	private sealed class Other(WebApplication app, string url) : IAsyncDisposable
	{
		public string Url => url;

		public static async Task<Other> Start()
		{
			var builder = WebApplication.CreateSlimBuilder();
			builder.WebHost.UseUrls("http://127.0.0.1:0");
			builder.Logging.ClearProviders();
			var app = builder.Build();
			app.Map("/{**path}", async context =>
			{
				using var reader = new StreamReader(context.Request.Body);
				var body = await reader.ReadToEndAsync();
				var sent = context.Request.Headers;
				context.Response.Headers.Append("Set-Cookie", "theirs=1");
				context.Response.StatusCode = StatusCodes.Status202Accepted;
				await context.Response.WriteAsync(
					$"{context.Request.Method} {context.Request.Path}{context.Request.QueryString} body={body} " +
						$"cookie={sent.Cookie} authorization={sent.Authorization} token={sent["RequestVerificationToken"]}"
				);
			});
			await app.StartAsync();
			return new Other(app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
		}

		public async ValueTask DisposeAsync() => await app.DisposeAsync();
	}

	private static HttpRequestMessage Request(HttpMethod method, string path, string? body = null, string type = "application/json")
	{
		var request = new HttpRequestMessage(method, path);
		if (body is not null)
			request.Content = new StringContent(body, Encoding.UTF8, type);
		request.Headers.Add("Cookie", "session=secret");
		request.Headers.Add("Authorization", "Bearer secret");
		return request;
	}

	[Test]
	public async Task The_request_is_passed_on_without_the_apps_secrets()
	{
		await using var other = await Other.Start();
		await using var host = await Host.Start(upstream: other.Url);
		using var request = Request(HttpMethod.Put, "/assets/7/mirror/a/b%20c?q=1", """{"x":1}""");

		using var response = await host.Client.SendAsync(request);
		var saw = await response.Content.ReadAsStringAsync();

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		saw.Should().Be("PUT /items/7/a/b%20c?q=1 body={\"x\":1} cookie= authorization= token=");
		response.Headers.Contains("Set-Cookie").Should().BeFalse();
		response.Headers.GetValues("X-Trace").Should().Equal("all");
	}

	[Test]
	[Arguments("/assets/7/mirror/%252e%252e/admin")]
	[Arguments("/assets/7/mirror/a%5C..%5Cadmin")]
	public async Task A_path_cannot_climb_out_of_the_destination(string path)
	{
		await using var other = await Other.Start();
		await using var host = await Host.Start(upstream: other.Url);

		using var response = await host.Send(HttpMethod.Get, path);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task A_post_a_form_could_send_needs_the_token_in_a_header()
	{
		await using var other = await Other.Start();
		await using var host = await Host.Start(upstream: other.Url);

		using var form = Request(HttpMethod.Post, "/assets/7/mirror", "a=1", "application/x-www-form-urlencoded");
		using var json = Request(HttpMethod.Post, "/assets/7/mirror", "{}");
		using var refused = await host.Client.SendAsync(form);
		using var passed = await host.Client.SendAsync(json);

		(refused.StatusCode, passed.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.Accepted));
	}

	[Test]
	public async Task A_service_that_is_not_there_is_a_502_problem()
	{
		await using var host = await Host.Start();

		using var response = await host.Send(HttpMethod.Get, "/assets/7/mirror");

		response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
		response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
	}
}
