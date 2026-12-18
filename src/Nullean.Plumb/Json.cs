using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nullean.Plumb;

[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
[JsonSerializable(typeof(IReadOnlyList<Notice>))]
// what the fields of a query record are described with
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(byte))]
[JsonSerializable(typeof(sbyte))]
[JsonSerializable(typeof(short))]
[JsonSerializable(typeof(ushort))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(ulong))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(char))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(DateTime))]
[JsonSerializable(typeof(DateTimeOffset))]
[JsonSerializable(typeof(DateOnly))]
[JsonSerializable(typeof(TimeOnly))]
[JsonSerializable(typeof(TimeSpan))]
[JsonSerializable(typeof(Uri))]
internal sealed partial class PlumbJsonContext : JsonSerializerContext;

internal sealed class JsonRepresentation : IRepresentation
{
	public const string NoticesHeader = "Plumb-Notices";

	public string Type => "application";
	public string Subtype => "json";
	public int Preference => 10;
	public bool HandlesForms => false;

	public bool CanRead(HttpRequest request) => request.HasJsonContentType();

	private static string Name(Type type) => type.IsGenericType ? $"IReadOnlyList<{type.GenericTypeArguments[0].FullName}>" : type.FullName ?? type.Name;

	/// <summary>A module's entity the app's JSON resolver cannot serialise would answer an empty 500: the app stops at start instead, naming it.</summary>
	public static void EnsureResolvable<T>(IServiceProvider services, Type module)
	{
		var options = services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
		foreach (var type in new[] { typeof(T), typeof(IReadOnlyList<T>) })
		{
			try
			{
				_ = options.GetTypeInfo(type);
			}
			catch (NotSupportedException)
			{
				throw new InvalidOperationException(
					$"{module.Name} answers JSON, and the app's JSON resolver has no metadata for '{Name(type)}'. " +
						$"Add [JsonSerializable(typeof({Name(type)}))] to your JsonSerializerContext and pass it with AddModules().AddJson(YourJson.Default)."
				);
			}
		}
	}

	private static JsonSerializerOptions Options(HttpContext context) =>
		context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

	// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
	private static JsonTypeInfo<TValue> Info<TValue>(HttpContext context) => (JsonTypeInfo<TValue>)Options(context).GetTypeInfo(typeof(TValue));
#pragma warning restore CA2263

	public async ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class
	{
		var info = Info<T>(context);
		var body = context.Request.BodyReader;
		while (true)
		{
			var read = await body.ReadAsync(context.RequestAborted).ConfigureAwait(false);
			if (!read.IsCompleted)
			{
				// keep everything: the value is read once, straight from the pipe's own buffers
				body.AdvanceTo(read.Buffer.Start, read.Buffer.End);
				continue;
			}
			try
			{
				return Deserialize(read.Buffer, info);
			}
			finally
			{
				body.AdvanceTo(read.Buffer.End);
			}
		}
	}

	private static Bound<T> Deserialize<T>(ReadOnlySequence<byte> body, JsonTypeInfo<T> info) where T : class
	{
		var options = info.Options;
		var reader = new Utf8JsonReader(
			body,
			new JsonReaderOptions
			{
				AllowTrailingCommas = options.AllowTrailingCommas,
				CommentHandling = options.ReadCommentHandling,
				MaxDepth = options.MaxDepth,
			}
		);
		try
		{
			var value = JsonSerializer.Deserialize(ref reader, info);
			// throws on anything after the value
			_ = reader.Read();
			return value is null ? new Bound<T>(null, Problems.BadRequest("The body is empty.", null), []) : new Bound<T>(value, null, []);
		}
		catch (JsonException e)
		{
			// only now is it worth a second look: "this is not JSON" and "this is not the shape I expect" are different answers
			return new Bound<T>(null, NotJson(body) ?? WrongShape(e), []);
		}
	}

	private static ProblemDetails? NotJson(ReadOnlySequence<byte> body)
	{
		try
		{
			using var _ = JsonDocument.Parse(body);
			return null;
		}
		catch (JsonException e)
		{
			return Problems.BadRequest("The body is not valid JSON.", $"Line {e.LineNumber + 1}, position {e.BytePositionInLine + 1}.");
		}
	}

	private static HttpValidationProblemDetails WrongShape(JsonException e)
	{
		var path = e.Path is null or "$" ? "" : e.Path.TrimStart('$').TrimStart('.');
		return Problems.Validation(new Dictionary<string, string[]>
		{
			[path] = [path.Length == 0 ? "The body does not have the expected shape." : "The value has the wrong type."]
		});
	}

	public Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
	{
		switch (reply)
		{
			case Reply<T>.Listed { Paged: true } page:
				return Page(context, page);
			case Reply<T>.Listed listed:
				return Value(context, listed.Items, Info<IReadOnlyList<T>>(context), StatusCodes.Status200OK, []);
			case Reply<T>.Streamed streamed:
				return Stream(context, streamed.Items, Info<T>(context));
			case Reply<T>.Shown shown:
				return Value(context, shown.Item, Info<T>(context), StatusCodes.Status200OK, []);
			case Reply<T>.Created created:
				context.Response.Headers.Location = created.Location;
				return Value(context, created.Item, Info<T>(context), StatusCodes.Status201Created, created.Notices);
			case Reply<T>.Accepted accepted:
				return Accepted(context, accepted);
			case Reply<T>.Changed { Value: null }:
			case Reply<T>.Removed:
				context.Response.StatusCode = StatusCodes.Status204NoContent;
				return Task.CompletedTask;
			case Reply<T>.Changed changed:
				return Value(context, changed.Value, Options(context).GetTypeInfo(changed.Value.GetType()), StatusCodes.Status200OK, changed.Notices);
			// a validate route answers a refusal as the write would, and says nothing more when there is none
			case Reply<T>.Checked check when !check.Violations.Any(v => v.Severity == Severity.Error):
				context.Response.StatusCode = StatusCodes.Status204NoContent;
				return Task.CompletedTask;
			case Reply<T>.Checked check:
				return Refused(context, check.Violations);
			case Reply<T>.Rejected rejected:
				return Refused(context, rejected.Violations);
			case Reply<T>.Failed failed:
				return Problems.WriteAsync(context, failed.Problem);
			default:
				throw new InvalidOperationException($"JSON has no answer for {reply.GetType().Name}.");
		}
	}

	// 202: the run's id, and where to follow it when it can be followed
	private static async Task Accepted<T>(HttpContext context, Reply<T>.Accepted accepted) where T : class
	{
		context.Response.StatusCode = StatusCodes.Status202Accepted;
		if (accepted.Preferred)
			context.Response.Headers["Preference-Applied"] = "respond-async";
		context.Response.ContentType = "application/json; charset=utf-8";
		if (accepted.Location is not null)
		{
			context.Response.Headers.Location = accepted.Location;
			context.Response.Headers.RetryAfter = JobStatusRoutes.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}
		var body = context.Response.BodyWriter;
		using (var writer = new Utf8JsonWriter(body))
		{
			writer.WriteStartObject();
			writer.WriteString("id", accepted.Id.Value);
			writer.WriteString("status", "pending");
			if (accepted.Location is not null)
				writer.WriteString("location", accepted.Location);
			writer.WriteEndObject();
		}
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	private static Task Refused(HttpContext context, IReadOnlyList<Violation> violations)
	{
		var problem = Problems.Validation(Keys(context, violations));
		problem.Status = Problems.Status(violations, StatusCodes.Status400BadRequest);
		return Problems.WriteAsync(context, problem);
	}

	// written by hand, so the app registers its entity and not a wrapper around it
	private static async Task Page<T>(HttpContext context, Reply<T>.Listed page) where T : class
	{
		var items = Info<IReadOnlyList<T>>(context);
		context.Response.ContentType = "application/json; charset=utf-8";
		var body = context.Response.BodyWriter;
		using (var writer = new Utf8JsonWriter(body))
		{
			writer.WriteStartObject();
			writer.WritePropertyName("items");
			JsonSerializer.Serialize(writer, page.Items, items);
			writer.WriteString("next", page.Next);
			if (page.Total is { } total)
				writer.WriteNumber("total", total);
			writer.WriteEndObject();
		}
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	// an array, sent item by item
	private static async Task Stream<T>(HttpContext context, IAsyncEnumerable<T> items, JsonTypeInfo<T> info)
	{
		context.Response.ContentType = "application/json; charset=utf-8";
		var body = context.Response.BodyWriter;
		using var writer = new Utf8JsonWriter(body);
		writer.WriteStartArray();
		await foreach (var item in items.WithCancellation(context.RequestAborted).ConfigureAwait(false))
		{
			JsonSerializer.Serialize(writer, item, info);
			writer.Flush();
			_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
		}
		writer.WriteEndArray();
		writer.Flush();
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	// keys follow the serializer's naming, so they match what the client sent; a rule about the whole value keeps its id
	internal static Dictionary<string, string[]> Keys(HttpContext context, IReadOnlyList<Violation> violations)
	{
		var naming = Options(context).PropertyNamingPolicy;
		return violations
			.Where(v => v.Severity == Severity.Error)
			.GroupBy(v => v.Member is null ? v.ConstraintId ?? "" : Rename(v.Member, naming))
			.ToDictionary(g => g.Key, g => g.Select(v => v.Message).ToArray());
	}

	private static string Rename(string path, JsonNamingPolicy? naming) =>
		naming is null
			? path
			: string.Join('.', path.Split('.').Select(segment =>
			{
				var index = segment.IndexOf('[', StringComparison.Ordinal);
				return index < 0 ? naming.ConvertName(segment) : naming.ConvertName(segment[..index]) + segment[index..];
			}));

	private static async Task Value<TValue>(HttpContext context, TValue value, JsonTypeInfo<TValue> info, int status, IReadOnlyList<Violation> notices)
	{
		context.Response.StatusCode = status;
		if (notices.Count == 0)
		{
			await context.Response.WriteAsJsonAsync(value, info, cancellationToken: context.RequestAborted).ConfigureAwait(false);
			return;
		}
		await WithNotices(context, writer => JsonSerializer.Serialize(writer, value, info), notices).ConfigureAwait(false);
	}

	private static async Task Value(HttpContext context, object value, JsonTypeInfo info, int status, IReadOnlyList<Violation> notices)
	{
		context.Response.StatusCode = status;
		if (notices.Count == 0)
		{
			await context.Response.WriteAsJsonAsync(value, info, cancellationToken: context.RequestAborted).ConfigureAwait(false);
			return;
		}
		await WithNotices(context, writer => JsonSerializer.Serialize(writer, value, info), notices).ConfigureAwait(false);
	}

	// written by hand: an anonymous wrapper type has no generated JSON metadata
	private static async Task WithNotices(HttpContext context, Action<Utf8JsonWriter> value, IReadOnlyList<Violation> notices)
	{
		context.Response.ContentType = "application/json; charset=utf-8";
		// says the value is wrapped, which a generated client has to know before it reads it
		context.Response.Headers[NoticesHeader] = notices.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
		var body = context.Response.BodyWriter;
		using (var writer = new Utf8JsonWriter(body))
		{
			writer.WriteStartObject();
			writer.WritePropertyName("value");
			value(writer);
			writer.WriteStartArray("notices");
			foreach (var notice in notices)
			{
				writer.WriteStartObject();
				writer.WriteString("member", notice.Member);
				writer.WriteString("constraintId", notice.ConstraintId);
				writer.WriteString("severity", notice.Severity.ToString());
				writer.WriteString("message", notice.Message);
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
			writer.WriteEndObject();
		}
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}
}
