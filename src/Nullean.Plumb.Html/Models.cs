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
public sealed record Page(string Title, RazorSlice Body)
{
	/// <summary>
	/// What the page was given: a composer's view model, or else its <see cref="ListModel{T}"/>, <see cref="ShowModel{T}"/> or
	/// <see cref="FormModel{T}"/>. Null on an error or confirm page. A layout reads what it needs from it through an interface of yours.
	/// </summary>
	public object? Model { get; init; }

	/// <summary>The module that answered, for a layout that marks where you are.</summary>
	public Type? Module { get; init; }

	/// <summary>The response's status code.</summary>
	public int Status { get; init; } = StatusCodes.Status200OK;

	/// <summary>
	/// What a layout puts in its <c>&lt;head&gt;</c>. htmx does not swap a 4xx answer by default, which would hide a form with its errors; this tells
	/// it to swap a 422. It does nothing in a page without htmx. Followed by what every registered <see cref="IHeadContent"/> adds.
	/// </summary>
	public IHtmlContent Head { get; init; } = Htmx;

	internal static IHtmlContent Htmx { get; } = new HtmlString(
		"<meta name=\"htmx-config\" content='{\"responseHandling\":[{\"code\":\"204\",\"swap\":false},{\"code\":\"[23]..\",\"swap\":true}," +
			"{\"code\":\"422\",\"swap\":true},{\"code\":\"409\",\"swap\":true},{\"code\":\"412\",\"swap\":true},{\"code\":\"[45]..\",\"swap\":false,\"error\":true}]}'>"
	);
}

public abstract record PageModel(CsrfToken Csrf)
{
	/// <summary>
	/// A button that posts to <paramref name="action"/>: how a page offers Delete or an action. With <c>EnhanceWithHtmx()</c>, name a
	/// <paramref name="region"/> by its id and the button acts in place: only that element is replaced, with what it is on this page
	/// afterwards.
	/// </summary>
	public IHtmlContent Button(string action, string text, string css = "btn", Attributes? attributes = null, string? region = null) =>
		Markup.Button(Csrf, action, text, css, attributes, Enhanced ? region : null);

	internal bool Enhanced { get; init; }

	/// <summary>What this user may do here: by each endpoint's authorization and, on an item's page, its When.</summary>
	public ModuleOperations Allowed { get; init; } = new(false, false, false, [], []);

	/// <summary><c>"update"</c>, <c>"delete"</c>, <c>"create"</c> or the name of an action.</summary>
	public bool Can(string operation) => operation switch
	{
		"create" => Allowed.Create,
		"update" => Allowed.Update,
		"delete" => Allowed.Delete,
		_ => Allowed.ItemActions.Contains(operation) || Allowed.CollectionActions.Contains(operation)
	};
}

public sealed record ListModel<T>(IReadOnlyList<T> Items, CsrfToken Csrf) : PageModel(Csrf)
{
	/// <summary>The link to the next page of a paged list; null on the last.</summary>
	public string? NextPage { get; init; }
}

public sealed record ShowModel<T>(T Item, CsrfToken Csrf) : PageModel(Csrf);

public sealed record FormModel<T>(Form<T> Form, CsrfToken Csrf) : PageModel(Csrf) where T : class;
