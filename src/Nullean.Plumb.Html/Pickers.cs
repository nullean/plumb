using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Html;

/// <summary>One thing a property may be: the <paramref name="Value"/> a form posts and the <paramref name="Label"/> a person reads.</summary>
/// <param name="Value">What a form posts.</param>
/// <param name="Label">What a person reads.</param>
public sealed record Choice(string Value, string Label)
{
	/// <summary>
	/// Where the thing chosen is: a page shows the label as a link to it. A path from the root (<c>/authors/3</c>) or an <c>http</c> or <c>https</c> address; anything else
	/// (<c>javascript:</c>, a protocol-relative <c>//host</c>) is not made a link.
	/// </summary>
	public string? Url { get; init; }
}

/// <summary>What <see cref="HtmlRegistration.WithChoices{T}"/> registers: where the choices of one property come from.</summary>
internal sealed record ChoiceSource(Type Owner, string Property, Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<Choice>>> Load)
{
	/// <summary>When there is one, the choices are too many to list: <see cref="Load"/> is the first of them, and these find the rest.</summary>
	public Func<IServiceProvider, string, CancellationToken, ValueTask<IReadOnlyList<Choice>>>? Search { get; init; }

	public Func<IServiceProvider, string, CancellationToken, ValueTask<Choice?>>? Find { get; init; }
}

/// <summary>What was read for the page being written: the choices, which of the properties are searched for, and where the search is.</summary>
internal sealed record LoadedChoices(Dictionary<(Type, string), IReadOnlyList<Choice>> Choices, HashSet<(Type, string)> Searching, string Root);

/// <summary>
/// The choices of the request being answered. They are read before a page is written, because the default pages are built by synchronous
/// code, and kept for the length of the write.
/// </summary>
internal static class Pickers
{
	private static readonly AsyncLocal<LoadedChoices?> Current = new();

	/// <param name="context">The request.</param>
	/// <param name="owner">The type whose page is written.</param>
	/// <param name="current">What the records on the page have for a property, to find the names of those that a search would not list.</param>
	public static async ValueTask<LoadedChoices?> LoadAsync(HttpContext context, Type owner, Func<string, IEnumerable<string>>? current = null)
	{
		var sources = context.RequestServices.GetServices<ChoiceSource>().Where(s => s.Owner == owner).ToArray();
		if (sources.Length == 0)
			return null;
		var loaded = new LoadedChoices([], [], context.Request.PathBase.Value ?? "");
		foreach (var source in sources)
		{
			var choices = await source.Load(context.RequestServices, context.RequestAborted).ConfigureAwait(false);
			if (source.Find is { } find)
			{
				_ = loaded.Searching.Add((owner, source.Property));
				// a record whose choice the first of them does not have still shows its name
				var more = new List<Choice>(choices);
				foreach (var key in (current?.Invoke(source.Property) ?? []).Where(k => k.Length is > 0 and <= 200).Distinct())
					if (
						more.TrueForAll(c => c.Value != key) &&
						await find(context.RequestServices, key, context.RequestAborted).ConfigureAwait(false) is { } found
					)
						more.Add(found);
				choices = more;
			}
			loaded.Choices[(owner, source.Property)] = choices;
		}
		return loaded;
	}

	// not in the async method that loads: what it sets on an AsyncLocal is gone when it returns
	public static IDisposable Enter(LoadedChoices? loaded)
	{
		if (loaded is null)
			return Scope.None;
		var before = Current.Value;
		Current.Value = loaded;
		return new Scope(before);
	}

	public static IReadOnlyList<Choice>? Of(Type owner, string property) => Current.Value?.Choices.GetValueOrDefault((owner, property));

	/// <summary>Where the choices of this property are searched, when there are too many to list.</summary>
	public static string? SearchUrl(Type owner, string property) =>
		Current.Value is { } loaded && loaded.Searching.Contains((owner, property))
			? $"{loaded.Root}{ChoiceSearch.Path}/{Uri.EscapeDataString(owner.Name)}/{Uri.EscapeDataString(property)}"
			: null;

	/// <summary>What a person reads for a value: the label of its choice, or the value when it is none of them.</summary>
	public static string? Label(Type owner, string property, string? value) =>
		Of(owner, property) is { } choices && value is not null ? choices.FirstOrDefault(c => c.Value == value)?.Label ?? value : value;

	/// <summary>Where the choice a value stands for is, when the choice says and it is somewhere safe to link to.</summary>
	public static string? Url(Type owner, string property, string? value) =>
		Of(owner, property)?.FirstOrDefault(c => c.Value == value)?.Url is { } url && Safe(url) ? url : null;

	internal static bool Safe(string url) =>
		(url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)) || url.StartsWith(
			"https://",
			StringComparison.OrdinalIgnoreCase
		) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

	private sealed class Scope(LoadedChoices? before) : IDisposable
	{
		public static readonly Scope None = new(null);

		public void Dispose()
		{
			if (this != None)
				Current.Value = before;
		}
	}
}
