using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Nullean.Plumb;

/// <summary>Where a form posts to and what it is for, so a rejected value can be shown in the form it came from.</summary>
public sealed record FormTarget(string Action, string Cancel, bool IsNew)
{
	/// <summary>The version the form was filled from, sent back with it in a hidden field.</summary>
	public string? Version { get; init; }
}

/// <summary>What happened, before anyone decides how to say it.</summary>
public abstract record Reply<T> where T : class
{
	private Reply()
	{ }

	public sealed record Listed(IReadOnlyList<T> Items) : Reply<T>
	{
		/// <summary>The call returns a page at a time, so a client is told what comes next.</summary>
		public bool Paged { get; init; }

		public string? Next { get; init; }

		public string? Previous { get; init; }

		public long? Total { get; init; }

		public PageJump? Jump { get; init; }
	}

	/// <summary>A list whose items arrive one at a time.</summary>
	public sealed record Streamed(IAsyncEnumerable<T> Items) : Reply<T>;

	public sealed record Shown(T Item) : Reply<T>;

	/// <summary>The empty or filled form, before anything was posted. Only representations that handle forms see it.</summary>
	public sealed record Editing(T? Item, FormTarget Target) : Reply<T>;

	public sealed record Created(T Item, string Location, IReadOnlyList<Violation> Notices) : Reply<T>;

	/// <summary>An update or an action: <paramref name="Value"/> is what to answer with, null for nothing.</summary>
	public sealed record Changed(object? Value, string Location, IReadOnlyList<Violation> Notices) : Reply<T>;

	/// <summary>
	/// An action started a job instead of doing the work now: <paramref name="Id"/> is the run, <paramref name="Location"/> its status resource when it can be
	/// followed, and <paramref name="Back"/> where a browser goes when it cannot. <paramref name="Preferred"/> is true when the client asked for it with
	/// <c>Prefer: respond-async</c>.
	/// </summary>
	public sealed record Accepted(JobRunId Id, string? Location, string Back, bool Preferred) : Reply<T>;

	/// <summary>A browser asking to delete: the page that asks "are you sure" before anything is posted.</summary>
	public sealed record Confirming(T Item, FormTarget Target) : Reply<T>;

	public sealed record Removed(string Location) : Reply<T>;

	public sealed record Rejected(IReadOnlyList<Violation> Violations, T? Attempted, FormTarget? Target) : Reply<T>;

	/// <summary>
	/// What a validate route says of a value: it was read and checked, and nothing was written. It would be accepted when
	/// <see cref="Violations"/> holds no error.
	/// </summary>
	public sealed record Checked(T Value, IReadOnlyList<Violation> Violations, FormTarget? Target) : Reply<T>;

	/// <summary>Anything else that is not a success: 404, a body that cannot be read, a missing antiforgery token.</summary>
	public sealed record Failed(ProblemDetails Problem) : Reply<T>;
}

/// <summary>A body read into a value, or the problem that stopped it. <see cref="Violations"/> are per-field errors found while reading.</summary>
public sealed record Bound<T>(T? Value, ProblemDetails? Problem, IReadOnlyList<Violation> Violations) where T : class
{
	/// <summary>The client asked to see the form again (a row added or removed), not to save it: nothing is checked and no service is called.</summary>
	public bool Redisplay { get; init; }
}

/// <summary>One way of talking to a client: the media type it answers in, the bodies it can read and how it says what happened.</summary>
public interface IRepresentation
{
	string Type { get; }

	string Subtype { get; }

	/// <summary>Lower wins when a client accepts several equally.</summary>
	int Preference { get; }

	/// <summary>Adds the routes a browser needs (<c>/new</c>, <c>/edit</c>, <c>POST /{id}</c>, <c>/delete</c>) and requires antiforgery tokens.</summary>
	bool HandlesForms { get; }

	bool CanRead(HttpRequest request);

	/// <summary><paramref name="current"/> is the stored value an update starts from, when there is one.</summary>
	ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class;

	Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class;
}

/// <summary>Picks a representation from the Accept header: by quality, then by how specific the matching range is.</summary>
public static class Negotiation
{
	public static IRepresentation? Pick(HttpRequest request, IEnumerable<IRepresentation> offered)
	{
		var ordered = offered.OrderBy(r => r.Preference).ToArray();
		var accept = request.GetTypedHeaders().Accept;
		if (accept.Count == 0)
			return ordered.FirstOrDefault();

		IRepresentation? best = null;
		var bestQuality = 0d;
		foreach (var representation in ordered)
		{
			double? quality = null;
			var specificity = -1;
			foreach (var range in accept)
			{
				var s = range.MatchesAllTypes
					? 0
					: !range.Type.Equals(representation.Type, StringComparison.OrdinalIgnoreCase)
						? -1
						: range.MatchesAllSubTypes ? 1 : range.SubType.Equals(representation.Subtype, StringComparison.OrdinalIgnoreCase) ? 2 : -1;
				if (s > specificity)
				{
					specificity = s;
					quality = range.Quality ?? 1d;
				}
			}
			if (quality is > 0 && quality > bestQuality)
			{
				best = representation;
				bestQuality = quality.Value;
			}
		}
		return best;
	}
}
