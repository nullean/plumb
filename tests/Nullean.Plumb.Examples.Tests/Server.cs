using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Jot.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Nullean.Plumb.Examples.Tests;

/// <summary>One of the example apps, fresh per test (its notes are in memory).</summary>
public sealed partial class Server<TMarker> : IAsyncDisposable where TMarker : class
{
	private readonly WebApplicationFactory<TMarker> _factory;

	/// <summary>In Development, a test's default, a frontend is read from its output folder; Production serves the embedded one.</summary>
	public Server(string environment = "Development")
	{
		_factory = new WebApplicationFactory<TMarker>().WithWebHostBuilder(b => b.UseEnvironment(environment));
		Client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
	}

	public HttpClient Client { get; }

	public async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? accept = "application/json", object? json = null)
	{
		using var request = new HttpRequestMessage(method, path);
		if (accept is not null)
			request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
		if (json is not null)
			request.Content = JsonContent.Create(json);
		return await Client.SendAsync(request);
	}

	public async Task<Note[]> Notes(string root = "")
	{
		// asked for by name: a request with no Accept header gets the page
		using var response = await Send(HttpMethod.Get, $"{root}/notes");
		return (await response.Content.ReadFromJsonAsync<Note[]>())!;
	}

	public async Task<string> Page(string path)
	{
		using var response = await Send(HttpMethod.Get, path, "text/html");
		return await response.Content.ReadAsStringAsync();
	}

	/// <summary>A form post with the token of the page it came from; the client keeps the cookie.</summary>
	public async Task<HttpResponseMessage> Post(string path, string from, params (string Name, string Value)[] fields)
	{
		var token = Token().Match(await Page(from)).Groups[1].Value;
		return await Client.PostAsync(
			path,
			new FormUrlEncodedContent([new("__RequestVerificationToken", token), .. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))])
		);
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	public async ValueTask DisposeAsync() => await _factory.DisposeAsync();
}
