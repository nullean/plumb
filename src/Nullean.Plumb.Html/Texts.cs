using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

/// <summary>What <see cref="HtmlRegistration.WithTexts"/> registers: the translation of the words Plumb writes into its default pages.</summary>
internal sealed record HtmlTexts(Func<HttpContext, string, string?> Translate);

/// <summary>
/// The words of the default pages (<c>New</c>, <c>Delete {0}?</c>, a field's label, an action's name) for the request being answered. The default
/// pages are built by code that has no request, so the one being written is kept for the length of its write.
/// </summary>
internal static class Texts
{
	private static readonly AsyncLocal<Func<string, string?>?> Current = new();

	/// <summary>Translates for the length of the returned scope; a host that registered no texts costs nothing.</summary>
	public static IDisposable Enter(HttpContext context)
	{
		if (context.RequestServices.GetService(typeof(HtmlTexts)) is not HtmlTexts texts)
			return Scope.None;
		var before = Current.Value;
		Current.Value = english => texts.Translate(context, english);
		return new Scope(before);
	}

	/// <summary>The English text, or what the host says it is in the language of this request.</summary>
	public static string T(string english) => Current.Value?.Invoke(english) is { Length: > 0 } translated ? translated : english;

	/// <summary>A text with one blank in it: <c>"Delete {0}?"</c> with the name of the item.</summary>
	public static string T(string english, string value) => T(english).Replace("{0}", value, StringComparison.Ordinal);

	private sealed class Scope(Func<string, string?>? before) : IDisposable
	{
		public static readonly Scope None = new(null);

		public void Dispose()
		{
			if (this != None)
				Current.Value = before;
		}
	}
}
