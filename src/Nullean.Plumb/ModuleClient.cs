using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace Nullean.Plumb;

/// <summary>Writes a <c>{Entity}Client</c> for the module, over <see cref="HttpClient"/>: what <see cref="ModuleClient"/> is the base of.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class GenerateClientAttribute : Attribute;

/// <summary>The module refused, or could not answer.</summary>
public sealed class ModuleClientException(HttpStatusCode status, ProblemDetails? problem, IReadOnlyDictionary<string, string[]> errors) : HttpRequestException(
	problem?.Title ?? $"The module answered {(int)status}.",
	null,
	status
)
{
	public ProblemDetails? Problem { get; } = problem;

	/// <summary>What was wrong with which field, for a body or a query that broke a rule.</summary>
	public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>A warning that did not stop the request.</summary>
public sealed record ClientNotice(string? Member, string? ConstraintId, string Message);

/// <summary>An item of a module that declares <c>Version</c>, with what to send back to change it.</summary>
public sealed record Versioned<T>(T Value, string Version);

/// <summary>A download. Disposing it closes the response.</summary>
public sealed class ClientFile : IDisposable
{
	private readonly HttpResponseMessage _response;

	internal ClientFile(HttpResponseMessage response, Stream content) => (_response, Content) = (response, content);

	public Stream Content { get; }

	public string? ContentType => _response.Content.Headers.ContentType?.ToString();

	public string? FileName =>
		_response.Content.Headers.ContentDisposition is { } disposition ? disposition.FileNameStar ?? disposition.FileName?.Trim('"') : null;

	public void Dispose() => _response.Dispose();
}

/// <summary>
/// What a generated client is made of. The <see cref="HttpClient"/>'s <c>BaseAddress</c> is where the modules are mapped, their prefix
/// included, and the options are the ones that describe the module's types: <c>AppJson.Default.Options</c>.
/// </summary>
public abstract class ModuleClient(HttpClient http, JsonSerializerOptions json)
{
	/// <summary>Told about the warnings an answer came with.</summary>
	public Action<IReadOnlyList<ClientNotice>>? OnNotices { get; set; }

	// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
	private JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)json.GetTypeInfo(typeof(T));
#pragma warning restore CA2263

	/// <summary>A request body as the module reads it.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected HttpContent Body<T>(T value) => System.Net.Http.Json.JsonContent.Create(value, Info<T>());

	/// <summary>A JSON Merge Patch: the members to change, with null to clear one.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected static HttpContent MergePatch(System.Text.Json.Nodes.JsonObject changes) =>
		new StringContent(changes.ToJsonString(), Encoding.UTF8, "application/merge-patch+json");

	// a POST that is not JSON has to prove it is not another site's form, so one with nothing to say says nothing as JSON
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected static HttpContent NoBody() => new StringContent("{}", Encoding.UTF8, "application/json");

	/// <summary>Adds one property of a query record to a path.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected static string Query(string path, string name, object? value)
	{
		if (value is null)
			return path;
		if (value is IEnumerable many and not string)
			return many.Cast<object?>().Aggregate(path, (current, one) => Query(current, name, one));
		var text = value switch
		{
			bool flag => flag ? "true" : "false",
			DateTime or DateTimeOffset or DateOnly or TimeOnly => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
			_ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
		};
		var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
		return $"{path}{separator}{Uri.EscapeDataString(name)}={Uri.EscapeDataString(text)}";
	}

	/// <summary>One value in a path.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected static string Segment(object value) => Uri.EscapeDataString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");

	/// <summary>
	/// Sends one request. A refusal throws <see cref="ModuleClientException"/>, except a 404 when <paramref name="missing"/> allows it, which is
	/// null.
	/// </summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async Task<HttpResponseMessage?> Send(
		HttpMethod method,
		string path,
		HttpContent? content,
		CancellationToken cancellation,
		string? version = null,
		string? idempotencyKey = null,
		bool missing = false,
		string accept = "application/json"
	)
	{
		var root = http.BaseAddress ?? throw new InvalidOperationException("Give the HttpClient a BaseAddress: where the modules are mapped.");
		using var request = new HttpRequestMessage(method, new Uri(root.AbsoluteUri.TrimEnd('/') + path)) { Content = content };
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
		if (version is not null)
			_ = request.Headers.TryAddWithoutValidation("If-Match", version);
		if (idempotencyKey is not null)
			request.Headers.Add(Idempotency.Header, idempotencyKey);
		var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
		if (response.IsSuccessStatusCode)
			return response;
		using (response)
		{
			if (missing && response.StatusCode == HttpStatusCode.NotFound)
				return null;
			throw await Refusal(response, cancellation).ConfigureAwait(false);
		}
	}

	private static async Task<ModuleClientException> Refusal(HttpResponseMessage response, CancellationToken cancellation)
	{
		var errors = new Dictionary<string, string[]>();
		ProblemDetails? problem = null;
		if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
		{
			var body = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
			var read = JsonSerializer.Deserialize(body, PlumbJsonContext.Default.HttpValidationProblemDetails);
			problem = read;
			foreach (var (field, messages) in read?.Errors ?? new Dictionary<string, string[]>())
				errors[field] = messages;
		}
		return new ModuleClientException(response.StatusCode, problem, errors);
	}

	/// <summary>The value of an answer, without the notices it may be wrapped with.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async Task<T> Read<T>(HttpResponseMessage response, CancellationToken cancellation)
	{
		using (response)
		{
			var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
			if (!response.Headers.Contains(JsonRepresentation.NoticesHeader))
				return (await JsonSerializer.DeserializeAsync(stream, Info<T>(), cancellation).ConfigureAwait(false))!;
			using var document = await JsonDocument.ParseAsync(stream, default, cancellation).ConfigureAwait(false);
			Notify(document.RootElement);
			return document.RootElement.GetProperty("value").Deserialize(Info<T>())!;
		}
	}

	private void Notify(JsonElement wrapped) =>
		OnNotices?.Invoke([
			.. wrapped
				.GetProperty("notices")
				.EnumerateArray()
				.Select(
					n => new ClientNotice(
						n.GetProperty("member").GetString(),
						n.GetProperty("constraintId").GetString(),
						n.GetProperty("message").GetString() ?? ""
					)
				)
		]);

	/// <summary><see cref="Read{T}"/> with the version the answer named.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async Task<Versioned<T>> ReadVersioned<T>(HttpResponseMessage response, CancellationToken cancellation)
	{
		var version = response.Headers.ETag?.ToString() ?? "";
		return new Versioned<T>(await Read<T>(response, cancellation).ConfigureAwait(false), version);
	}

	/// <summary>A page: the items, and what to ask for the next with.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async Task<Paged<T>> ReadPage<T>(HttpResponseMessage response, CancellationToken cancellation)
	{
		using (response)
		{
			var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
			using var document = await JsonDocument.ParseAsync(stream, default, cancellation).ConfigureAwait(false);
			var root = document.RootElement;
			var info = Info<T>();
			return new Paged<T>(
				[.. root.GetProperty("items").EnumerateArray().Select(item => item.Deserialize(info)!)],
				root.TryGetProperty("next", out var next) ? next.GetString() : null
			)
			{ Total = root.TryGetProperty("total", out var total) && total.ValueKind == JsonValueKind.Number ? total.GetInt64() : null };
		}
	}

	/// <summary>Items as they arrive.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async IAsyncEnumerable<T> Stream<T>(string path, [EnumeratorCancellation] CancellationToken cancellation)
	{
		using var response = (await Send(HttpMethod.Get, path, null, cancellation).ConfigureAwait(false))!;
		var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
		await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable(stream, Info<T>(), cancellation).ConfigureAwait(false))
			yield return item!;
	}

	/// <summary>Server-sent events, each one an item.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async IAsyncEnumerable<T> Events<T>(string path, [EnumeratorCancellation] CancellationToken cancellation)
	{
		using var response = (await Send(HttpMethod.Get, path, null, cancellation, accept: "text/event-stream").ConfigureAwait(false))!;
		var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
		var info = Info<T>();
		await foreach (var item in SseParser
			.Create(stream, (_, data) => JsonSerializer.Deserialize(data, info)!)
			.EnumerateAsync(cancellation)
			.ConfigureAwait(false))
			yield return item.Data;
	}

	/// <summary>A file, open for reading.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	protected async Task<ClientFile?> File(string path, CancellationToken cancellation)
	{
		var response = await Send(HttpMethod.Get, path, null, cancellation, missing: true, accept: "*/*").ConfigureAwait(false);
		return response is null ? null : new ClientFile(response, await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false));
	}
}
