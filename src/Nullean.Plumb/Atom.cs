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

/// <summary>One entry of an Atom feed. <paramref name="Url"/> is absolute and is the entry's id too.</summary>
public sealed record AtomEntry(string Title, string Url, DateTimeOffset Updated, string? Summary = null);

/// <summary>Writes an Atom feed (RFC 4287) for pages that are not a module's list, such as <c>MapContent</c>'s.</summary>
public static class AtomFeed
{
	/// <summary>The feed at the absolute address <paramref name="self"/>, with the newest entry's date as its <c>updated</c>. Text is escaped and what XML cannot hold is dropped.</summary>
	public static string Render(string title, string self, IReadOnlyList<AtomEntry> entries)
	{
		var updated = entries.Count == 0 ? DateTimeOffset.UnixEpoch : entries.Max(e => e.Updated);
		var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<feed xmlns=\"http://www.w3.org/2005/Atom\">\n");
		_ = text.Append("<title>").Append(AtomRepresentation.Encode(title)).Append("</title>\n");
		_ = text.Append("<id>").Append(AtomRepresentation.Encode(self)).Append("</id>\n");
		_ = text.Append("<link rel=\"self\" type=\"application/atom+xml\" href=\"").Append(AtomRepresentation.Encode(self)).Append("\"/>\n");
		_ = text.Append("<updated>").Append(AtomRepresentation.Time(updated)).Append("</updated>\n");
		foreach (var entry in entries)
		{
			_ = text.Append("<entry>\n<title>").Append(AtomRepresentation.Encode(entry.Title)).Append("</title>\n");
			_ = text
				.Append("<id>")
				.Append(AtomRepresentation.Encode(entry.Url))
				.Append("</id>\n<link href=\"")
				.Append(AtomRepresentation.Encode(entry.Url))
				.Append("\"/>\n");
			_ = text.Append("<updated>").Append(AtomRepresentation.Time(entry.Updated)).Append("</updated>\n");
			if (entry.Summary is { Length: > 0 } summary)
				_ = text.Append("<summary>").Append(AtomRepresentation.Encode(summary)).Append("</summary>\n");
			_ = text.Append("</entry>\n");
		}
		return text.Append("</feed>\n").ToString();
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
		return AtomFeed.Render(
			feed.Title,
			self,
			[
				.. items.Select(
					item => new AtomEntry(
						feed.EntryTitle(item),
						module.ItemPath(context, item) is { } path ? origin + path : self,
						feed.Updated(item),
						feed.Summary?.Invoke(item)
					)
				)
			]
		);
	}

	internal static string Time(DateTimeOffset value) =>
		value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

	// markup characters, and the control characters XML 1.0 has no way to write
	internal static string Encode(string value) =>
		WebUtility.HtmlEncode(string.Concat(value.Where(c => c is '\t' or '\n' or '\r' or (>= ' ' and not '\uFFFE' and not '\uFFFF'))));
}
