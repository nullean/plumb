using Microsoft.AspNetCore.Html;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>A slice that can write a form: <c>@using (var f = BeginForm(Model.Form)) { @f.Input(n =&gt; n.Title) }</c>.</summary>
public abstract class Slice<TModel> : RazorSlice<TModel>
{
	protected FormScope<T> BeginForm<T>(Form<T> form, string css = "form") where T : class
	{
		WriteHtml(Markup.OpenForm(form.Csrf, form.Action, css));
		return new FormScope<T>(form, () => WriteLiteral("</form>"));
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
