using Microsoft.AspNetCore.Html;
using Microsoft.Extensions.DependencyInjection;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>A slice that can write a form: <c>@using (var f = BeginForm(Model.Form)) { @f.Input(n =&gt; n.Title) }</c>.</summary>
public abstract class Slice<TModel> : RazorSlice<TModel>
{
	protected FormScope<T> BeginForm<T>(Form<T> form, string css = "form", Attributes? attributes = null) where T : class
	{
		var htmx = HttpContext?.RequestServices.GetService<HtmxOptions>() is null ? null : new FormEnhancement(form.Action);
		WriteHtml(Markup.OpenForm(form.Csrf, form.Action, css, attributes, htmx?.FormId, files: form.Fields.Any(f => f.Kind == InputKind.File)));
		WriteHtml(Markup.DefaultSubmit);
		WriteHtml(Markup.Version(form.Target.Version));
		return new FormScope<T>(form, content => WriteHtml(content), () => WriteLiteral("</form>"), htmx);
	}
}

// used when the app has no Common/Layout.cshtml of its own
internal sealed class DefaultLayout(Page page) : RazorSlice
{
	public override async Task ExecuteAsync()
	{
		WriteLiteral("<!DOCTYPE html><html lang=\"");
		Write(HtmlLanguage.Of(HttpContext));
		WriteLiteral("\"><head><meta charset=\"utf-8\">");
		WriteLiteral("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
		WriteHtml(page.Head);
		if (!Styles.Present(page.Head))
			WriteHtml(this.PlumbStyles());
		WriteLiteral("<title>");
		Write(page.Title);
		WriteLiteral("</title></head><body>");
		// ahead of the page, so swapping a part of the page leaves it
		if (HttpContext?.RequestServices.GetService<HtmxOptions>() is not null)
			WriteHtml(this.PlumbNotices());
		_ = await RenderPartialAsync(page.Body).ConfigureAwait(false);
		WriteLiteral("</body></html>");
	}
}

// A page without its layouts, below any messages still waiting: RazorSlices renders a partial on its own, whatever layout it declares.
internal sealed class PartialSlice(RazorSlice page) : RazorSlice
{
	public override async Task ExecuteAsync()
	{
		WriteHtml(this.PlumbNotices());
		_ = await RenderPartialAsync(page).ConfigureAwait(false);
	}
}

/// <summary>A page written in C#, usable wherever a slice is.</summary>
internal sealed class HtmlSlice(IHtmlContent content) : RazorSlice
{
	public override Task ExecuteAsync()
	{
		WriteHtml(content);
		return Task.CompletedTask;
	}
}
