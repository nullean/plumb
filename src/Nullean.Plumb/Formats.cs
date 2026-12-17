using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

// `/notes/1.json`, `/notes.html` and `?format=json` choose the representation the way an Accept header does, for a link, an address bar and
// a curl. It runs before routing, so the suffix never reaches a route's `{id}`. What the request says beats what Accept says.
internal sealed class FormatsFilter(PlumbOptions options) : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			if (options.Formats)
			{
				Dictionary<string, string>? formats = null;
				_ = app.Use((context, pipeline) => Serve(context, pipeline, formats ??= Tokens(context.RequestServices.GetServices<IRepresentation>())));
			}
			next(app);
		};

	private static async Task Serve(HttpContext context, RequestDelegate next, IReadOnlyDictionary<string, string> formats)
	{
		if (context.Request.Query.TryGetValue("format", out var asked) && asked.Count > 0)
		{
			var token = asked[0]!.Trim().TrimStart('.').ToLowerInvariant();
			if (!formats.TryGetValue(token, out var type))
			{
				await Problems.WriteAsync(
					context,
					Problems.Of(
						StatusCodes.Status406NotAcceptable,
						"Not a format this offers.",
						$"format={token}: use one of {string.Join(", ", formats.Keys.Order())}."
					)
				).ConfigureAwait(false);
				return;
			}
			context.Request.Headers.Accept = type;
		}
		else if (Suffix(context.Request.Path.Value, formats) is { } found)
		{
			context.Request.Path = found.Path;
			context.Request.Headers.Accept = found.Type;
		}
		await next(context).ConfigureAwait(false);
	}

	// the extension of the last segment, when it names a representation this app has
	internal static (string Path, string Type)? Suffix(string? path, IReadOnlyDictionary<string, string> formats)
	{
		if (path is not { Length: > 1 })
			return null;
		var slash = path.LastIndexOf('/');
		var dot = path.LastIndexOf('.');
		if (dot <= slash + 1 || dot == path.Length - 1)
			return null;
		return formats.TryGetValue(path[(dot + 1)..].ToLowerInvariant(), out var type) ? (path[..dot], type) : null;
	}

	// json for application/json, html for text/html, atom for application/atom+xml (and xml)
	internal static Dictionary<string, string> Tokens(IEnumerable<IRepresentation> representations)
	{
		var formats = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var representation in representations.OrderByDescending(r => r.Preference))
		{
			var type = $"{representation.Type}/{representation.Subtype}";
			var subtype = representation.Subtype.ToLowerInvariant();
			formats[subtype] = type;
			var plus = subtype.IndexOf('+', StringComparison.Ordinal);
			if (plus > 0)
				formats[subtype[..plus]] = type;
		}
		return formats;
	}
}

public sealed partial class PlumbBuilder
{
	/// <summary>
	/// Lets a request choose its representation in the address: <c>/notes/1.json</c>, <c>/notes.html</c> or <c>/notes?format=json</c>, with the
	/// subtype of the media type (<c>json</c>, <c>html</c>) as the name. It beats <c>Accept</c>; an unknown <c>format</c> is a <c>406</c> and
	/// an unknown extension is left in the path. Off by default, because an id such as <c>report.json</c> would be read as a format.
	/// </summary>
	public PlumbBuilder WithFormatsInTheAddress()
	{
		_options.Formats = true;
		return this;
	}
}
