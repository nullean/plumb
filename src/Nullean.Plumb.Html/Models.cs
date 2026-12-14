using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>The anti-forgery token every HTML form carries.</summary>
public sealed record CsrfToken(string FieldName, string Value)
{
	public static CsrfToken For(HttpContext context)
	{
		var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
		return new CsrfToken(tokens.FormFieldName, tokens.RequestToken!);
	}
}

/// <summary>What a layout gets: a title and the page to put in it with <c>@await RenderPartialAsync(Model.Body)</c>.</summary>
public sealed record Page(string Title, RazorSlice Body);

public abstract record PageModel(CsrfToken Csrf)
{
	/// <summary>A button that posts to <paramref name="action"/>: how a page offers Delete or an action.</summary>
	public IHtmlContent Button(string action, string text, string css = "btn") => Markup.Button(Csrf, action, text, css);
}

public sealed record ListModel<T>(IReadOnlyList<T> Items, CsrfToken Csrf) : PageModel(Csrf);

public sealed record ShowModel<T>(T Item, CsrfToken Csrf) : PageModel(Csrf);

public sealed record FormModel<T>(Form<T> Form, CsrfToken Csrf) : PageModel(Csrf) where T : class;
