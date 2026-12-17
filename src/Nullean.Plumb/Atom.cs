using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>What a list says about itself as an Atom feed (RFC 4287).</summary>
internal sealed record FeedDescription<T>(string Title, Func<T, string> EntryTitle, Func<T, DateTimeOffset> Updated, Func<T, string?>? Summary) where T : class;

public sealed partial class ListOperation<T, TService>
{
	internal FeedDescription<T>? FeedOf;

	/// <summary>
	/// The list as an Atom feed too: <c>Accept: application/atom+xml</c> (or <c>/notes.atom</c>, with <c>WithFormatsInTheAddress()</c>) answers
	/// one entry for each item, linked to the item's address. A reader subscribes to what is already a route.
	/// </summary>
	public ListOperation<T, TService> Feed(string title, Func<T, string> entryTitle, Func<T, DateTimeOffset> updated, Func<T, string?>? summary = null)
	{
		FeedOf = new FeedDescription<T>(title, entryTitle, updated, summary);
		return this;
	}
}

// `application/atom+xml`, for a list that said how with `Feed`. Anything else asked for as Atom is answered as JSON would answer it.
internal sealed class AtomRepresentation(IServiceProvider services) : IRepresentation
{
	public string Type => "application";
	public string Subtype => "atom+xml";
	public int Preference => 30;
	public bool HandlesForms => false;

	public bool CanRead(HttpRequest request) => false;

	public ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class =>
		new(new Bound<T>(null, Problems.Of(StatusCodes.Status415UnsupportedMediaType, "Atom is for reading; send JSON or a form."), []));

	public async Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
	{
		var endpoint = context.GetEndpoint();
		if (
			reply is Reply<T>.Listed listed && endpoint?.Metadata.GetMetadata<FeedDescription<T>>() is { } feed &&
			endpoint.Metadata.GetMetadata<ModuleEndpoint>() is { } module
		)
		{
			context.Response.ContentType = "application/atom+xml; charset=utf-8";
			await context.Response.WriteAsync(Write(feed, listed.Items, module, context), context.RequestAborted).ConfigureAwait(false);
			return;
		}
		if (services.GetServices<IRepresentation>().FirstOrDefault(r => r.Subtype == "json") is { } json)
			await json.WriteAsync(context, reply).ConfigureAwait(false);
		else
			await Problems.WriteAsync(
				context,
				Problems.Of(StatusCodes.Status406NotAcceptable, "There is no feed for this.", "Ask for application/json.")
			).ConfigureAwait(false);
	}

	internal static string Write<T>(FeedDescription<T> feed, IReadOnlyList<T> items, ModuleEndpoint module, HttpContext context) where T : class
	{
		var origin = $"{context.Request.Scheme}://{context.Request.Host}";
		var self = origin + module.Path(context);
		var updated = items.Count == 0 ? DateTimeOffset.UnixEpoch : items.Max(feed.Updated);
		var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<feed xmlns=\"http://www.w3.org/2005/Atom\">\n");
		_ = text.Append("<title>").Append(Encode(feed.Title)).Append("</title>\n");
		_ = text.Append("<id>").Append(Encode(self)).Append("</id>\n");
		_ = text.Append("<link rel=\"self\" type=\"application/atom+xml\" href=\"").Append(Encode(self)).Append("\"/>\n");
		_ = text.Append("<updated>").Append(Time(updated)).Append("</updated>\n");
		foreach (var item in items)
		{
			var link = module.ItemPath(context, item) is { } path ? origin + path : self;
			_ = text.Append("<entry>\n<title>").Append(Encode(feed.EntryTitle(item))).Append("</title>\n");
			_ = text.Append("<id>").Append(Encode(link)).Append("</id>\n<link href=\"").Append(Encode(link)).Append("\"/>\n");
			_ = text.Append("<updated>").Append(Time(feed.Updated(item))).Append("</updated>\n");
			if (feed.Summary?.Invoke(item) is { Length: > 0 } summary)
				_ = text.Append("<summary>").Append(Encode(summary)).Append("</summary>\n");
			_ = text.Append("</entry>\n");
		}
		return text.Append("</feed>\n").ToString();
	}

	private static string Time(DateTimeOffset value) =>
		value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

	// markup characters, and the control characters XML 1.0 has no way to write
	internal static string Encode(string value) =>
		WebUtility.HtmlEncode(string.Concat(value.Where(c => c is '\t' or '\n' or '\r' or (>= ' ' and not '\uFFFE' and not '\uFFFF'))));
}
