using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb;

// `QUERY /notes` (the HTTP QUERY method, a safe request with a body) takes the list's query record as a JSON object. Its members become the
// values of the query string the list already reads, so the record is read, checked and answered exactly as for GET and nothing about it is
// written twice. A value of the address is kept unless the body names it too.
internal static class QueryBody
{
	private const long Limit = 1_000_000;

	public static RequestDelegate Read(RequestDelegate list) =>
		async context =>
		{
			var request = context.Request;
			if (
				!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
				!type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
			)
			{
				await Problems.WriteAsync(
					context,
					Problems.Of(
						StatusCodes.Status415UnsupportedMediaType,
						"A QUERY says what it asks as application/json.",
						"Send a Content-Type of application/json."
					)
				).ConfigureAwait(false);
				return;
			}
			if (request.ContentLength > Limit)
			{
				await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status413PayloadTooLarge, "The query is too large.")).ConfigureAwait(false);
				return;
			}
			var values = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
			foreach (var (key, value) in request.Query)
				values[key] = value;
			try
			{
				using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					throw new JsonException("The body is not an object.");
				foreach (var property in document.RootElement.EnumerateObject())
				{
					if (Flatten(property.Value) is { } flat)
						values[property.Name] = flat;
				}
			}
			// an InvalidOperationException is a string that is not text (a lone surrogate): valid JSON that System.Text.Json cannot read as a string
			catch (Exception e) when (e is JsonException or InvalidOperationException)
			{
				await Problems.WriteAsync(
					context,
					Problems.BadRequest("The query could not be read.", e is JsonException ? e.Message : "A string is not valid text.")
				).ConfigureAwait(false);
				return;
			}
			request.Query = new QueryCollection(values);
			await list(context).ConfigureAwait(false);
		};

	// a string, a number, a boolean, or an array of them; null is as good as not saying
	private static StringValues? Flatten(JsonElement value) => value.ValueKind switch
	{
		JsonValueKind.Null or JsonValueKind.Undefined => null,
		JsonValueKind.String => value.GetString(),
		JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
		JsonValueKind.Array => new StringValues([.. value.EnumerateArray().Select(e => (Flatten(e) ?? default).ToString()).Where(s => s.Length > 0)]),
		_ => throw new JsonException("A value of the query is a string, a number, a boolean or an array of them.")
	};
}
