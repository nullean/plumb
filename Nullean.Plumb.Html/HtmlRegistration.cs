using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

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
		return builder.AddRepresentation<HtmlRepresentation>();
	}
}
