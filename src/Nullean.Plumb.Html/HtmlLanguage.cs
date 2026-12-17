using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>What <see cref="HtmlRegistration.WithLanguage(Nullean.Plumb.PlumbBuilder, string)"/> registers: the language of the page of this request.</summary>
internal sealed record HtmlLanguage(Func<HttpContext, string?> Choose)
{
	public const string Default = "en";

	public static string Of(HttpContext? context) =>
		context?.RequestServices.GetService<HtmlLanguage>()?.Choose(context) is { Length: > 0 } language ? language : Default;
}

public static class LanguageSlices
{
	/// <summary>The language of this request's page, for a layout of your own: <c>&lt;html lang="@this.Language()"&gt;</c>.</summary>
	public static string Language(this RazorSlice slice) => HtmlLanguage.Of(slice.HttpContext);
}
