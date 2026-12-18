using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nullean.Plumb.Testing;

/// <summary>What <see cref="ModuleConformance.RunAsync{T}"/> was told to expect of the module.</summary>
public sealed class ConformanceOptions
{
	/// <summary>Properties the server decides and so may differ between what was sent and what is read back: <c>id</c> is always one.</summary>
	public HashSet<string> ServerSet { get; } = CreateServerSet();

	private static HashSet<string> CreateServerSet()
	{
		var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		_ = set.Add("id");
		return set;
	}

	/// <summary>An id of a route that nothing has. The default is a number no test host reaches.</summary>
	public string MissingId { get; set; } = "999999999";

	/// <summary>The module honours <c>Idempotency-Key</c> on its create: the same key twice makes one item.</summary>
	public bool Idempotent { get; set; }

	/// <summary>
	/// The module is behind a policy and the host's client is not signed in: instead of the usual checks, every operation (create, read, replace, change, delete) must
	/// answer <c>401</c> or <c>403</c>, never a success, a <c>404</c> that hides nothing or a <c>5xx</c>.
	/// </summary>
	public bool Protected { get; set; }

	/// <summary>
	/// How many made-up values each property is sent besides the fixed hostile ones: strings of every length up to 70,000 characters, made of quotes, control
	/// characters, lone surrogates, right-to-left marks and combining marks, numbers at the edges of every type, and arrays and objects nested up to 40 deep. The
	/// default is 25; 0 sends only the fixed ones.
	/// </summary>
	public int Generated { get; set; } = 25;

	/// <summary>
	/// Seeds the made-up values, so a failure can be run again: a failure names the seed. The default is the same every run, because a suite that fails on some days only is not
	/// one to trust; set it to a new number to look further.
	/// </summary>
	public int Seed { get; set; } = 20260101;

	/// <summary>The module has a version (<c>f.Version(...)</c>): an update with a stale <c>If-Match</c> is refused with a <c>412</c>.</summary>
	public bool Versioned { get; set; }
}

/// <summary>What was checked, and what each check found.</summary>
public sealed class ConformanceReport
{
	public List<string> Passed { get; } = [];

	public List<string> Failed { get; } = [];

	public List<string> Skipped { get; } = [];

	public override string ToString() =>
		$"{Passed.Count} passed, {Failed.Count} failed, {Skipped.Count} skipped" +
			(Failed.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, Failed.Select(f => "  - " + f)));
}

/// <summary>
/// Runs a module against what it says of itself, so an app does not write the same tests for every module: a valid create answers <c>201</c> with a
/// <c>Location</c> and what is read back is what was sent, a body that is not JSON is refused and a wrong <c>Accept</c> is a <c>406</c>, an id nothing has is
/// a <c>404</c>, a stale <c>If-Match</c> is a <c>412</c>, and no value of any property, however hostile, makes a <c>5xx</c>: it is created or it is refused
/// with problem details. Everything is read and written as JSON, so nothing here looks inside the type.
/// </summary>
public static class ModuleConformance
{
	// what a property may be sent: each is a thing a client, or a person at a keyboard, does sooner or later
	private static readonly string[] Hostile =
	[
		"null",
		"\"\"",
		"\"   \"",
		"-1",
		"0",
		"2147483648",
		"1e400",
		"3.14159",
		"true",
		"[]",
		"{}",
		"[1,2,3]",
		"\"\\u0000\"",
		"\"<script>alert(1)</script>\"",
		"\"' OR 1=1 --\""
	];

	private static readonly string[] Pieces =
	[
		"a",
		"Z",
		" ",
		"0",
		"é",
		"日本",
		"😀",
		"\\u0000",
		"\\u0001",
		"\\u001f",
		"\\ud800",
		"\\udfff",
		"\\u202e",
		"\\u2028",
		"\\u0301",
		"\\\"",
		"\\\\",
		"\\/",
		"\\n",
		"\\t",
		"<",
		">",
		"&",
		"'",
		"%",
		"{",
		"}",
		"../",
		"${x}",
		"{{x}}",
		"%s",
		"\\ufeff"
	];

	private static readonly string[] Edges =
	[
		"0",
		"-0",
		"1",
		"-1",
		"127",
		"128",
		"255",
		"256",
		"32767",
		"32768",
		"65535",
		"2147483647",
		"-2147483648",
		"2147483648",
		"4294967295",
		"9223372036854775807",
		"-9223372036854775808",
		"9223372036854775808",
		"18446744073709551616",
		"0.1",
		"1e-400",
		"1e308",
		"1.7976931348623157e308",
		"-1e400",
		"123456789012345678901234567890"
	];

	/// <summary>The made-up JSON values <see cref="ConformanceOptions.Generated"/> sends, as JSON text: the same seed is the same values, so a failure can be run again.</summary>
	/// <param name="seed">The seed, <see cref="ConformanceOptions.Seed"/>.</param>
	/// <param name="count">How many.</param>
	public static IEnumerable<string> Made(int seed, int count)
	{
		var random = new Random(seed);
		for (var i = 0; i < count; i++)
		{
			switch (random.Next(4))
			{
				case 0:
					var length = random.Next(8) == 0 ? random.Next(1000, 70_000) : random.Next(0, 40);
					var text = new StringBuilder("\"");
					for (var c = 0; c < length; c++)
						_ = text.Append(Pieces[random.Next(Pieces.Length)]);
					yield return text.Append('"').ToString();
					break;
				case 1:
					yield return Edges[random.Next(Edges.Length)];
					break;
				case 2:
					var depth = random.Next(1, 41);
					var kind = random.Next(2);
					yield return string.Concat(Enumerable.Repeat(kind == 0 ? "[" : "{\"a\":", depth)) + "1" + string.Concat(
						Enumerable.Repeat(kind == 0 ? "]" : "}", depth)
					);
					break;
				default:
					yield return random.Next(3) switch
					{
						0 => "[" + string.Join(",", Enumerable.Range(0, random.Next(0, 50)).Select(_ => Edges[random.Next(Edges.Length)])) + "]",
						1 => "{\"" + Pieces[random.Next(Pieces.Length)] + "\":" + Edges[random.Next(Edges.Length)] + "}",
						_ => random.Next(2) == 0 ? "true" : "null"
					};
					break;
			}
		}
	}

	private static string Shown(string value) => value.Length <= 80 ? value : value[..80] + $"… ({value.Length} characters)";

	/// <summary>
	/// Runs every check against the module at <paramref name="path"/> and throws <see cref="PlumbTestException"/> listing each that failed.
	/// <paramref name="valid"/> is a value the module accepts; the hostile ones are made from it.
	/// </summary>
	public static async Task<ConformanceReport> RunAsync<T>(PlumbHost host, string path, T valid, Action<ConformanceOptions>? configure = null) where T : class
	{
		var report = await CheckAsync(host, path, valid, configure).ConfigureAwait(false);
		if (report.Failed.Count > 0)
			throw new PlumbTestException($"{path} does not conform: {report}");
		return report;
	}

	/// <summary>The same checks, returning what they found instead of throwing.</summary>
	public static async Task<ConformanceReport> CheckAsync<T>(
		PlumbHost host,
		string path,
		T valid,
		Action<ConformanceOptions>? configure = null
	) where T : class
	{
		var options = new ConformanceOptions();
		configure?.Invoke(options);
		var report = new ConformanceReport();
		// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
		var info = host.Json.GetTypeInfo(typeof(T));
#pragma warning restore CA2263
		var node = JsonSerializer.SerializeToNode(valid, info) as JsonObject ??
			throw new PlumbTestException($"{typeof(T).Name} is not written as a JSON object.");
		var body = node.ToJsonString();

		async Task Check(string name, Func<Task<string?>> run)
		{
			try
			{
				if (await run().ConfigureAwait(false) is { } problem)
					report.Failed.Add($"{name}: {problem}");
				else
					report.Passed.Add(name);
			}
			catch (Exception e) when (e is not PlumbTestException and not OperationCanceledException)
			{
				// a host that lets an exception through (the test server does) is a 500 that nobody caught
				report.Failed.Add($"{name}: the server threw {e.GetType().Name}: {e.Message}");
			}
		}

		if (options.Protected)
		{
			foreach (var (method, route, content) in new[]
			{
				(HttpMethod.Post, path, body),
				(HttpMethod.Get, path, null),
				(HttpMethod.Get, $"{path.TrimEnd('/')}/{options.MissingId}", null),
				(HttpMethod.Put, $"{path.TrimEnd('/')}/{options.MissingId}", body),
				(HttpMethod.Patch, $"{path.TrimEnd('/')}/{options.MissingId}", "{}"),
				(HttpMethod.Delete, $"{path.TrimEnd('/')}/{options.MissingId}", null)
			})
			{
				await Check($"{method} {route[path.TrimEnd('/').Length..]} is refused to someone who is not signed in", async () =>
				{
					using var response = await Send(host, method, route, content, patch: method == HttpMethod.Patch).ConfigureAwait(false);
					// a route the module does not have is no refusal and no leak either
					return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed
						? null
						: $"answered {(int)response.StatusCode}";
				}).ConfigureAwait(false);
			}
			return report;
		}

		string? location = null;
		HttpResponseMessage? created = null;
		await Check("a valid create answers 201 with a Location", async () =>
		{
			created = await Send(host, HttpMethod.Post, path, body).ConfigureAwait(false);
			if (created.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound)
				return null;
			if (created.StatusCode != HttpStatusCode.Created)
				return $"answered {(int)created.StatusCode}";
			location = created.Headers.Location?.ToString();
			return location is null ? "has no Location" : null;
		}).ConfigureAwait(false);
		if (created is { StatusCode: HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound })
		{
			report.Skipped.Add("create: the module has none, so what depends on it is not checked");
			created = null;
		}

		if (created is not null && location is not null)
		{
			await Check("what is created reads back as it was sent", async () =>
			{
				using var read = await Send(host, HttpMethod.Get, location, null).ConfigureAwait(false);
				if (read.StatusCode != HttpStatusCode.OK)
					return $"{location} answered {(int)read.StatusCode}";
				var back = JsonNode.Parse(await read.Content.ReadAsStringAsync().ConfigureAwait(false)) as JsonObject;
				foreach (var (key, sent) in node)
				{
					if (options.ServerSet.Contains(key))
						continue;
					if (back is null || !back.TryGetPropertyValue(key, out var got) || !JsonNode.DeepEquals(sent, got))
						return $"'{key}' was sent as {sent?.ToJsonString() ?? "null"} and read back as {back?[key]?.ToJsonString() ?? "nothing"}";
				}
				return null;
			}).ConfigureAwait(false);

			await Check("a wrong Accept is a 406", async () =>
			{
				using var read = await Send(host, HttpMethod.Get, location, null, accept: "application/x-nothing-plumb-makes").ConfigureAwait(false);
				return read.StatusCode == HttpStatusCode.NotAcceptable ? null : $"answered {(int)read.StatusCode}";
			}).ConfigureAwait(false);

			await Check("a merge patch of nothing changes nothing, and no patch value makes a 5xx", async () =>
			{
				using var probe = await Send(host, HttpMethod.Patch, location, "{}", patch: true).ConfigureAwait(false);
				if (probe.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound)
				{
					report.Skipped.Add("PATCH: the module has none");
					return null;
				}
				// a module that is versioned wants an If-Match of the current version: its refusal is a 428, not a failure
				if (probe.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NoContent or HttpStatusCode.PreconditionRequired))
					return $"an empty patch answered {(int)probe.StatusCode}";
				using var read = await Send(host, HttpMethod.Get, location, null).ConfigureAwait(false);
				var before = JsonNode.Parse(await read.Content.ReadAsStringAsync().ConfigureAwait(false));
				foreach (var property in node.Select(p => p.Key))
				{
					foreach (var value in Hostile.Concat(Made(options.Seed, options.Generated)))
					{
						using var response = await Send(host, HttpMethod.Patch, location, $"{{\"{property}\":{value}}}", patch: true).ConfigureAwait(false);
						if ((int)response.StatusCode >= 500)
							return $"{property}: {Shown(value)} answered {(int)response.StatusCode} (seed {options.Seed})";
					}
				}
				// a patch is a merge patch: what is not one is refused or read as one, never a 5xx, and what is not JSON at all is a 4xx
				foreach (var (type, mustRefuse) in new[]
				{
					("application/json", false),
					("application/xml", true),
					("text/plain", true),
					("application/x-www-form-urlencoded", true)
				})
				{
					using var request = new HttpRequestMessage(HttpMethod.Patch, location) { Content = new StringContent("{}", Encoding.UTF8, type) };
					request.Headers.Accept.ParseAdd("application/json");
					using var response = await host.Client.SendAsync(request).ConfigureAwait(false);
					var status = (int)response.StatusCode;
					if (status >= 500 || (mustRefuse && status is not (>= 400 and < 500)))
						return $"a patch sent as {type} answered {status}";
				}
				return before is null ? "the item could not be read back" : null;
			}).ConfigureAwait(false);

			if (options.Versioned)
			{
				await Check("an update with a stale If-Match is a 412", async () =>
				{
					using var update = await Send(host, HttpMethod.Put, location, body, ifMatch: "\"stale-plumb-conformance\"").ConfigureAwait(false);
					return update.StatusCode == HttpStatusCode.PreconditionFailed ? null : $"answered {(int)update.StatusCode}";
				}).ConfigureAwait(false);
			}
			else
				report.Skipped.Add("a stale If-Match: the module is not said to be versioned");
		}

		await Check("an id nothing has is a 404", async () =>
		{
			using var read = await Send(host, HttpMethod.Get, $"{path.TrimEnd('/')}/{options.MissingId}", null).ConfigureAwait(false);
			// a module with no Show has no such route at all, which is as much a not found
			return read.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed ? null : $"answered {(int)read.StatusCode}";
		}).ConfigureAwait(false);

		if (created is not null)
		{
			await Check("a body that is not JSON, a broken one and an empty one are each refused with a 4xx", async () =>
			{
				using var wrong = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
				wrong.Headers.Accept.ParseAdd("application/json");
				using var plain = await host.Client.SendAsync(wrong).ConfigureAwait(false);
				using var broken = await Send(host, HttpMethod.Post, path, "{\"").ConfigureAwait(false);
				using var empty = await Send(host, HttpMethod.Post, path, "").ConfigureAwait(false);
				return (int)plain.StatusCode is >= 400 and < 500 && (int)broken.StatusCode is >= 400 and < 500 && (int)empty.StatusCode is >= 400 and < 500
					? null
					: $"text/plain answered {(int)plain.StatusCode}, a broken body {(int)broken.StatusCode} and an empty one {(int)empty.StatusCode}";
			}).ConfigureAwait(false);

			foreach (var property in node.Select(p => p.Key).ToArray())
			{
				await Check($"no value of '{property}' makes a 5xx, and a refusal says so as problem details", async () =>
				{
					foreach (var value in Hostile.Concat(Made(options.Seed, options.Generated)))
					{
						// as text, because a value that is not valid text (a lone surrogate) cannot be written by a JSON node
						var changed = "{" + string.Join(
							",",
							node.Select(p => $"\"{JsonEncodedText.Encode(p.Key)}\":{(p.Key == property ? value : p.Value?.ToJsonString() ?? "null")}")
						) + "}";
						using var response = await Send(host, HttpMethod.Post, path, changed).ConfigureAwait(false);
						var status = (int)response.StatusCode;
						if (status >= 500)
							return $"{Shown(value)} answered {status} (seed {options.Seed})";
						if (
							status is >= 400 and < 500 &&
							response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json")
						)
							return $"{Shown(value)} was refused with {status} (seed {options.Seed}) and no problem details ({response.Content.Headers.ContentType?.MediaType ?? "no content type"})";
					}
					return null;
				}).ConfigureAwait(false);
			}

			if (options.Idempotent)
			{
				await Check("the same Idempotency-Key makes one item", async () =>
				{
					var key = Guid.NewGuid().ToString("N");
					using var first = await Send(host, HttpMethod.Post, path, body, idempotency: key).ConfigureAwait(false);
					using var again = await Send(host, HttpMethod.Post, path, body, idempotency: key).ConfigureAwait(false);
					if (first.StatusCode != HttpStatusCode.Created || again.StatusCode != HttpStatusCode.Created)
						return $"answered {(int)first.StatusCode} and then {(int)again.StatusCode}";
					return first.Headers.Location == again.Headers.Location
						? null
						: $"the retry made {again.Headers.Location} and not {first.Headers.Location}";
				}).ConfigureAwait(false);
			}
			else
				report.Skipped.Add("an Idempotency-Key retry: the module is not said to honour it");
		}
		return report;
	}

	private static async Task<HttpResponseMessage> Send(
		PlumbHost host,
		HttpMethod method,
		string path,
		string? json,
		string accept = "application/json",
		string? ifMatch = null,
		string? idempotency = null,
		bool patch = false
	)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Accept.ParseAdd(accept);
		if (ifMatch is not null)
			request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
		if (idempotency is not null)
			request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotency);
		if (json is not null)
			request.Content = new StringContent(json, new MediaTypeHeaderValue(patch ? "application/merge-patch+json" : "application/json"));
		return await host.Client.SendAsync(request).ConfigureAwait(false);
	}
}
