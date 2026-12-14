using Microsoft.AspNetCore.Http;
using RazorSlices;

namespace Nullean.Plumb.Html;

/// <summary>
/// Builds the model a <c>.cshtml</c> page of yours takes. <typeparamref name="TModel"/> says which page: <c>ShowModel&lt;Note&gt;</c> is
/// <c>Notes/ShowPage.cshtml</c>. A generic class, <c>AppComposer&lt;TModel&gt; : IViewComposer&lt;TModel, AppView&lt;TModel&gt;&gt;</c>,
/// builds the model of every page of yours that has no composer of its own. The generator finds composers and registers them as scoped.
/// </summary>
public interface IViewComposer<TModel, TView>
{
	ValueTask<TView> Compose(TModel model, HttpContext context);
}

/// <summary>Builds the model <c>Common/Layout.cshtml</c> takes. It runs for error pages too.</summary>
public interface ILayoutComposer<TLayout>
{
	ValueTask<TLayout> Compose(Page page, HttpContext context);
}

/// <summary>Builds the model <c>{Module}/Layout.cshtml</c> takes: <c>NotesModule</c> is <c>Notes/Layout.cshtml</c>.</summary>
public interface ILayoutComposer<TModule, TLayout>
{
	ValueTask<TLayout> Compose(Page page, HttpContext context);
}

/// <summary>A page ready to render, with the model it was given.</summary>
public sealed record PageView(RazorSlice Slice, object? Model);
