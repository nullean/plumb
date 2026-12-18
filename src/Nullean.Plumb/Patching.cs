using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nullean.Plumb;

/// <summary>
/// A change to part of a record, sent as a JSON Merge Patch (<see href="https://www.rfc-editor.org/rfc/rfc7396">RFC 7396</see>): <see cref="Value"/>
/// is the stored record with the patch applied, and <see cref="Fields"/> says which members the client sent. Plumb has already checked
/// <see cref="Value"/> as it checks an update: save it as it is, or read <see cref="IsSet"/> to write only what changed.
/// </summary>
public sealed class Patch<T> where T : class
{
	private readonly HashSet<string> _fields;

	internal Patch(T value, IReadOnlyList<string> fields)
	{
		Value = value;
		Fields = fields;
		_fields = new HashSet<string>(fields, StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>The stored record with the patch applied. The id is the one in the path.</summary>
	public T Value { get; }

	/// <summary>The top-level members the patch named, as the client wrote them, including those it set to null.</summary>
	public IReadOnlyList<string> Fields { get; }

	/// <summary>Whether the patch named <paramref name="member"/> (<c>nameof(Member.Email)</c>; case does not matter): sent as null, it is set and cleared.</summary>
	public bool IsSet(string member) => _fields.Contains(member);
}

public sealed class PatchOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, Patch<T>, RequestContext, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>
	/// Only for an item in this state: otherwise a 409. A <c>When</c> on <c>Update</c> applies to a patch as well. Needs Show, which loads the item.
	/// </summary>
	public PatchOperation<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public PatchOperation<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <summary>
	/// Only for a user the authorization policy allows, with the loaded item as its resource. The policy of <c>Update</c> applies to a patch as well,
	/// so a patch cannot do what an update may not. Needs Show, which loads the item.
	/// </summary>
	public PatchOperation<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	/// <summary>Null is a 404.</summary>
	public PatchOperation<T, TId, TService> Use(Func<TService, TId, Patch<T>, T?> call) => Set((s, id, p, _) => new(call(s, id, p)));

	public PatchOperation<T, TId, TService> Use(Func<TService, TId, Patch<T>, RequestContext, T?> call) => Set((s, id, p, r) => new(call(s, id, p, r)));

	public PatchOperation<T, TId, TService> UseResult(Func<TService, TId, Patch<T>, Result<T>> call) => Set((s, id, p, _) => new(call(s, id, p)));

	public PatchOperation<T, TId, TService> UseResult(Func<TService, TId, Patch<T>, RequestContext, Result<T>> call) =>
		Set((s, id, p, r) => new(call(s, id, p, r)));

	public PatchOperation<T, TId, TService> UseAsync(Func<TService, TId, Patch<T>, RequestContext, CancellationToken, ValueTask<T?>> call) =>
		Set(async (s, id, p, r) => await call(s, id, p, r, r.Cancellation).ConfigureAwait(false));

	public PatchOperation<T, TId, TService> UseAsync(Func<TService, TId, Patch<T>, CancellationToken, ValueTask<T?>> call) =>
		Set(async (s, id, p, r) => await call(s, id, p, r.Cancellation).ConfigureAwait(false));

	private PatchOperation<T, TId, TService> Set(Func<TService, TId, Patch<T>, RequestContext, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

// the body of a PATCH as OpenAPI says it: the merge patch media type, and JSON for the clients that do not know it
internal sealed class PatchBody(Type type) : IAcceptsMetadata
{
	public IReadOnlyList<string> ContentTypes { get; } = [Patching.MediaType, "application/json"];
	public Type? RequestType => type;
	public bool IsOptional => false;
}

internal static class Patching
{
	public const string MediaType = "application/merge-patch+json";

	public static bool CanRead(HttpRequest request) =>
		Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType, out var type) &&
			(type.MediaType.Equals(MediaType, StringComparison.OrdinalIgnoreCase) || type.MediaType.Equals(
				"application/json",
				StringComparison.OrdinalIgnoreCase
			));

	/// <summary>The stored value with the request body merged into it, or what is wrong with the patch.</summary>
	public static async ValueTask<(Patched<T>? Patched, ProblemDetails? Problem)> ReadAsync<T>(HttpContext context, T current) where T : class
	{
		var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
		// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
		var info = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
#pragma warning restore CA2263

		using var buffer = new MemoryStream();
		await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
		if (buffer.Length == 0)
			return (null, Problems.BadRequest("The body is empty.", null));

		JsonNode? patch;
		try
		{
			patch = JsonNode.Parse(
				buffer.GetBuffer().AsSpan(0, (int)buffer.Length),
				documentOptions: new JsonDocumentOptions
				{
					AllowTrailingCommas = options.AllowTrailingCommas,
					CommentHandling = options.ReadCommentHandling == JsonCommentHandling.Allow ? JsonCommentHandling.Skip : options.ReadCommentHandling,
					MaxDepth = options.MaxDepth
				}
			);
		}
		catch (JsonException e)
		{
			return (null, Problems.BadRequest("The body is not valid JSON.", $"Line {e.LineNumber + 1}, position {e.BytePositionInLine + 1}."));
		}
		if (patch is not JsonObject changes)
			return (null, Problems.BadRequest("A merge patch is a JSON object.", "Name the members to change; send null to clear one."));

		var merged = JsonSerializer.SerializeToNode(current, info);
		if (merged is not JsonObject target)
			return (null, Problems.Of(StatusCodes.Status500InternalServerError, $"{typeof(T).Name} is not a JSON object, so it cannot be patched."));

		var ignoreCase = options.PropertyNameCaseInsensitive;
		var refused = new Dictionary<string, string[]>();
		foreach (var (name, value) in changes)
		{
			// a property a record cannot hold null in is not cleared by a patch
			if (
				value is null && info.Properties.FirstOrDefault(p => Same(p.Name, name, ignoreCase)) is { } property &&
				(!property.IsSetNullable || (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null))
			)
				refused[name] = ["This cannot be cleared."];
		}
		if (refused.Count > 0)
			return (null, Problems.Validation(refused));
		Merge(target, changes, ignoreCase);
		try
		{
			var value = target.Deserialize(info);
			return value is null ? (null, Problems.BadRequest("The body is empty.", null)) : (new Patched<T>(value, [.. changes.Select(c => c.Key)]), null);
		}
		catch (JsonException e)
		{
			var path = e.Path is null or "$" ? "" : e.Path.TrimStart('$').TrimStart('.');
			return (null, Problems.Validation(new Dictionary<string, string[]> { [path] = ["The value has the wrong type."] }));
		}
		catch (InvalidOperationException)
		{
			// a string that is not text (a lone surrogate, "\ud800") is JSON that reads and cannot be read as a string: System.Text.Json says so with this and not a JsonException
			return (null, Problems.BadRequest("The body has a string that is not valid text.", null));
		}
	}

	private static bool Same(string a, string b, bool ignoreCase) => a.Equals(b, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	// RFC 7396, except that a null stays a null: a record has no way to leave a property out
	private static void Merge(JsonObject target, JsonObject patch, bool ignoreCase)
	{
		foreach (var (name, value) in patch)
		{
			var key = target.Select(t => t.Key).FirstOrDefault(k => Same(k, name, ignoreCase)) ?? name;
			if (value is JsonObject changes && target[key] is JsonObject existing)
				Merge(existing, changes, ignoreCase);
			else
				target[key] = value?.DeepClone();
		}
	}
}

internal sealed record Patched<T>(T Value, IReadOnlyList<string> Fields) where T : class;
