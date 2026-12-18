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
internal sealed record ChoiceSource(Type Owner, string Property, Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<Choice>>> Load);

/// <summary>
/// The choices of the request being answered. They are read before a page is written, because the default pages are built by synchronous
/// code, and kept for the length of the write.
/// </summary>
internal static class Pickers
{
	private static readonly AsyncLocal<Dictionary<(Type, string), IReadOnlyList<Choice>>?> Current = new();

	public static async ValueTask<Dictionary<(Type, string), IReadOnlyList<Choice>>?> LoadAsync(HttpContext context, Type owner)
	{
		var sources = context.RequestServices.GetServices<ChoiceSource>().Where(s => s.Owner == owner).ToArray();
		if (sources.Length == 0)
			return null;
		var loaded = new Dictionary<(Type, string), IReadOnlyList<Choice>>();
		foreach (var source in sources)
			loaded[(owner, source.Property)] = await source.Load(context.RequestServices, context.RequestAborted).ConfigureAwait(false);
		return loaded;
	}

	// not in the async method that loads: what it sets on an AsyncLocal is gone when it returns
	public static IDisposable Enter(Dictionary<(Type, string), IReadOnlyList<Choice>>? loaded)
	{
		if (loaded is null)
			return Scope.None;
		var before = Current.Value;
		Current.Value = loaded;
		return new Scope(before);
	}

	public static IReadOnlyList<Choice>? Of(Type owner, string property) => Current.Value?.GetValueOrDefault((owner, property));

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

	private sealed class Scope(Dictionary<(Type, string), IReadOnlyList<Choice>>? before) : IDisposable
	{
		public static readonly Scope None = new(null);

		public void Dispose()
		{
			if (this != None)
				Current.Value = before;
		}
	}
}
