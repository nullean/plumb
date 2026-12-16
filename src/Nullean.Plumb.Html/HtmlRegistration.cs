using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nullean.Plumb.Html;

public static class HtmlRegistration
{
	/// <summary>The generated <c>AddHtml()</c> calls this with the views it built.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static PlumbBuilder AddHtml(this PlumbBuilder builder, Action<HtmlViews> configure)
	{
		var views = new HtmlViews();
		configure(views);
		_ = builder.Services.AddAntiforgery();
		_ = builder.Services.AddSingleton(views);
		// the default stylesheet is a file of its own, answered ahead of the app's pipeline so that nothing has to map it
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, StylesFilter>());
		// a browser's 403, 404 and 500 that would have no body get a page
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, ErrorPagesFilter>());
		return builder.AddRepresentation<HtmlRepresentation>();
	}

	/// <summary>
	/// Makes the forms and buttons Plumb writes use htmx, where the page loads it. Without htmx they work as they did. It also
	/// adds the validate routes.
	/// </summary>
	public static PlumbBuilder EnhanceWithHtmx(this PlumbBuilder builder, Action<HtmxOptions>? configure = null)
	{
		var options = new HtmxOptions();
		configure?.Invoke(options);
		_ = builder.Services.AddSingleton(options);
		return builder.AddValidateRoutes();
	}

	/// <summary>
	/// Writes none of Plumb's styles. Without this they are in the page only where there is nothing else: no <c>Common/Layout.cshtml</c>
	/// and no stylesheet from an <see cref="IHeadContent"/>, or a layout that asks with <c>@this.PlumbStyles()</c>.
	/// </summary>
	public static PlumbBuilder WithoutDefaultStyles(this PlumbBuilder builder)
	{
		_ = builder.Services.AddSingleton<NoDefaultStyles>();
		return builder;
	}
}

internal sealed class StylesFilter : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use(Styles.Serve);
			next(app);
		};
}
