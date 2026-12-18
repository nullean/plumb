using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nullean.Plumb.Testing;

/// <summary>
/// An app, or some modules of one, running in memory. Nothing listens on a port: <see cref="Client"/> talks to the server directly.
/// Dispose it at the end of the test; each host has services of its own, so tests do not share state.
/// </summary>
public sealed partial class PlumbHost : IAsyncDisposable
{
	private readonly Func<ValueTask> _dispose;

	private PlumbHost(HttpClient client, IServiceProvider services, Func<ValueTask> dispose)
	{
		Client = client;
		Services = services;
		_dispose = dispose;
	}

	/// <summary>Sends requests to the app. It does not follow redirects, so a test sees the <c>303</c> a form answers with.</summary>
	public HttpClient Client { get; }

	/// <summary>The app's services: the stores and services behind the modules, to arrange a test with and to check what it did.</summary>
	public IServiceProvider Services { get; }

	/// <summary>The JSON options of the app, which describe the types of its modules: what a generated client takes next to its <see cref="HttpClient"/>.</summary>
	public JsonSerializerOptions Json => Services.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;

	/// <summary>A service of the app.</summary>
	public T Service<T>() where T : notnull => Services.GetRequiredService<T>();

	/// <summary>
	/// A generated client for the modules, over this host: <c>host.Typed((http, json) =&gt; new WidgetClient(http, json))</c>. A module's prefix is
	/// part of the host's address, so the client needs none.
	/// </summary>
	public T Typed<T>(Func<HttpClient, JsonSerializerOptions, T> create) where T : ModuleClient => create(Client, Json);

	/// <summary>
	/// Starts an app made of what the test says: the services, then where the modules are mapped. The test says it the way
	/// <c>Program.cs</c> does, so that one module is as small as a test wants.
	/// </summary>
	/// <example>
	/// <code>
	/// await using var host = await PlumbHost.StartAsync(
	///     b => { b.Services.AddSingleton&lt;WidgetService&gt;(); b.Services.AddModules().AddJson(); },
	///     app => app.MapModules());
	/// </code>
	/// </example>
	public static async Task<PlumbHost> StartAsync(Action<WebApplicationBuilder> services, Action<WebApplication> map)
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		services(builder);
		var app = builder.Build();
		map(app);
		await app.StartAsync().ConfigureAwait(false);
		var client = app.GetTestClient();
		return new PlumbHost(client, app.Services, async () =>
		{
			client.Dispose();
			await app.DisposeAsync().ConfigureAwait(false);
		});
	}

	/// <summary>
	/// Starts the whole app from its own <c>Program.cs</c>, with <typeparamref name="TEntryPoint"/> any type of its assembly. The app needs
	/// <c>public partial class Program;</c> when it uses top-level statements. <paramref name="replace"/> swaps what the test does not want for
	/// a fake: a database, a clock, an outside service.
	/// </summary>
	/// <param name="replace">Runs after the app's own registrations, so what it adds wins.</param>
	/// <param name="environment">The environment the app starts in; a frontend is read from its output folder in <c>Development</c>.</param>
	public static PlumbHost ForApp<TEntryPoint>(Action<IServiceCollection>? replace = null, string environment = "Development") where TEntryPoint : class
	{
		var factory = new WebApplicationFactory<TEntryPoint>().WithWebHostBuilder(b =>
		{
			_ = b.UseEnvironment(environment);
			if (replace is not null)
				_ = b.ConfigureTestServices(replace);
		});
		var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
		return new PlumbHost(client, factory.Services, async () =>
		{
			client.Dispose();
			await factory.DisposeAsync().ConfigureAwait(false);
		});
	}

	/// <summary>One request. <paramref name="accept"/> defaults to JSON; a request with no <c>Accept</c> header gets a page when the app has them.</summary>
	public async Task<HttpResponseMessage> SendAsync(
		HttpMethod method,
		string path,
		string? accept = "application/json",
		string? json = null,
		CancellationToken cancellation = default
	)
	{
		using var request = new HttpRequestMessage(method, path);
		if (accept is not null)
			request.Headers.Accept.ParseAdd(accept);
		if (json is not null)
			request.Content = new StringContent(json, MediaTypeHeaderValue.Parse("application/json"));
		return await Client.SendAsync(request, cancellation).ConfigureAwait(false);
	}

	/// <summary>A page, as a browser asks for it.</summary>
	public async Task<string> PageAsync(string path, CancellationToken cancellation = default)
	{
		using var response = await SendAsync(HttpMethod.Get, path, "text/html", cancellation: cancellation).ConfigureAwait(false);
		return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
	}

	/// <summary>
	/// Fills in a form as a browser does: reads <paramref name="from"/>, takes the antiforgery token and cookie it was given, and posts
	/// them with <paramref name="fields"/> to <paramref name="path"/>. Field names are the property names the form's inputs carry.
	/// </summary>
	public async Task<FormResponse> PostFormAsync(string path, string from, params (string Name, string Value)[] fields)
	{
		using var page = await Client.GetAsync(from).ConfigureAwait(false);
		var html = await page.Content.ReadAsStringAsync().ConfigureAwait(false);
		var token = Token().Match(html);
		if (!token.Success)
			throw new PlumbTestException($"{from} has no antiforgery token to post with. Does it render a form?");
		using var request = new HttpRequestMessage(HttpMethod.Post, path)
		{
			Content = new FormUrlEncodedContent([
				new("__RequestVerificationToken", token.Groups[1].Value),
				.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
			])
		};
		if (page.Headers.TryGetValues("Set-Cookie", out var cookies))
			request.Headers.Add("Cookie", cookies.Select(c => c.Split(';')[0]));
		var response = await Client.SendAsync(request).ConfigureAwait(false);
		return await FormResponse.ReadAsync(response).ConfigureAwait(false);
	}

	/// <summary>
	/// As <see cref="PostFormAsync"/>, as <c>multipart/form-data</c> with files: the form that has a file input. The token is a field of the body, as a page's is.
	/// </summary>
	public async Task<FormResponse> PostFilesAsync(
		string path,
		string from,
		(string Name, string Value)[] fields,
		params (string Name, string FileName, string ContentType, byte[] Content)[] files
	)
	{
		using var page = await Client.GetAsync(from).ConfigureAwait(false);
		var html = await page.Content.ReadAsStringAsync().ConfigureAwait(false);
		var token = Token().Match(html);
		if (!token.Success)
			throw new PlumbTestException($"{from} has no antiforgery token to post with. Does it render a form?");
		using var body = new MultipartFormDataContent { { new StringContent(token.Groups[1].Value), "__RequestVerificationToken" } };
		foreach (var (name, value) in fields)
			body.Add(new StringContent(value), name);
		foreach (var (name, fileName, contentType, content) in files)
		{
			var part = new ByteArrayContent(content);
			part.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
			body.Add(part, name, fileName);
		}
		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
		if (page.Headers.TryGetValues("Set-Cookie", out var cookies))
			request.Headers.Add("Cookie", cookies.Select(c => c.Split(';')[0]));
		var response = await Client.SendAsync(request).ConfigureAwait(false);
		return await FormResponse.ReadAsync(response).ConfigureAwait(false);
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	public ValueTask DisposeAsync() => _dispose();
}
