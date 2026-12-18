using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

internal sealed partial class ModuleMapper<T, TId, TService>
{
	private const int BulkLimit = 1000;

	// POST /bulk/{action}: an item action asked of several items at once, `id` for each in a form or {"ids": [...]} in JSON. Each is done on its
	// own, in order, and one that is not there or is not allowed now is left alone and said so: no all-or-nothing, which a service could not give.
	private void MapBulk(ItemAction<T, TId, TService> action)
	{
		if (!action.IsBulk || action.Call is not { } call || !_key.IsId || _f.Show.Call is not { } find)
			return;
		Alias(action, "/bulk/" + action.Name, Handler(false, async (context, representation) =>
		{
			if (await ReadIds(context, representation).ConfigureAwait(false) is not { } ids)
				return;
			var done = 0;
			var left = new List<Violation>();
			var leftIds = new List<(string, string)>();
			foreach (var raw in ids)
			{
				if (!_key.TryParse(raw, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
				{
					Leave(left, leftIds, raw, $"{raw} is not there.");
					continue;
				}
				if (action.Policy is { } policy && !await Authorized(context, policy, current).ConfigureAwait(false))
				{
					Leave(left, leftIds, raw, $"{raw} is not yours to change.");
					continue;
				}
				if (action.Allows is { } allows && !allows(current, Request(context)))
				{
					Leave(left, leftIds, raw, $"{raw} cannot be changed now.");
					continue;
				}
				var outcome = await Guard<T>(
					context,
					representation,
					null,
					new FormTarget(ModulePath(context), ModulePath(context), false),
					() => call(Service(context), id, Request(context))
				).ConfigureAwait(false);
				if (outcome is null)
					return;
				done++;
				await Publish(context, ChangeKind.Acted, Format(id), null, action.Name).ConfigureAwait(false);
			}
			if (context.Request.HasFormContentType)
			{
				left.Insert(0, Note($"{done} of {ids.Count} done."));
				await representation.WriteAsync(context, new Reply<T>.Changed(null, ModulePath(context), left)).ConfigureAwait(false);
				return;
			}
			// {"done": 2, "of": 3, "left": [{"id": "99", "reason": "99 is not there."}]}
			context.Response.ContentType = "application/json; charset=utf-8";
			await using var writer = new Utf8JsonWriter(context.Response.BodyWriter);
			writer.WriteStartObject();
			writer.WriteNumber("done", done);
			writer.WriteNumber("of", ids.Count);
			writer.WriteStartArray("left");
			foreach (var (raw, reason) in leftIds)
			{
				writer.WriteStartObject();
				writer.WriteString("id", raw);
				writer.WriteString("reason", reason);
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
			writer.WriteEndObject();
		}));
	}

	private static void Leave(List<Violation> left, List<(string, string)> ids, string raw, string reason)
	{
		left.Add(Note(reason));
		ids.Add((raw, reason));
	}

	private static Violation Note(string message) => new(message) { Severity = Severity.Warning };

	private static async Task<IReadOnlyList<string>?> ReadIds(HttpContext context, IRepresentation representation)
	{
		var ids = new List<string>();
		try
		{
			if (context.Request.HasFormContentType)
			{
				await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context).ConfigureAwait(false);
				ids.AddRange((await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))["id"].Where(i => !string.IsNullOrEmpty(i))!);
			}
			else
			{
				using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
				if (
					body.RootElement.ValueKind != JsonValueKind.Object ||
					!body.RootElement.TryGetProperty("ids", out var list) || list.ValueKind != JsonValueKind.Array
				)
					throw new JsonException("Send {\"ids\": [...]}.");
				foreach (var element in list.EnumerateArray())
					ids.Add(element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : element.GetRawText());
			}
		}
		// an InvalidOperationException is a string that is not text (a lone surrogate): valid JSON that System.Text.Json cannot read as a string
		catch (Exception e) when (e is JsonException or AntiforgeryValidationException or InvalidOperationException)
		{
			await representation.WriteAsync(context, new Reply<T>.Failed(Problems.BadRequest("That could not be read.", e.Message))).ConfigureAwait(false);
			return null;
		}
		if (ids.Count is 0 or > BulkLimit)
		{
			var problem = Problems.BadRequest("Choose something first.", $"Between 1 and {BulkLimit} ids.");
			await representation.WriteAsync(context, new Reply<T>.Failed(problem)).ConfigureAwait(false);
			return null;
		}
		return [.. ids.Distinct(StringComparer.Ordinal)];
	}
}
