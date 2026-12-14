using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb;

/// <summary>
/// Something every HTML page needs in its <c>&lt;head&gt;</c>. Register one and <c>Nullean.Plumb.Html</c> adds it to <c>@Model.Head</c>.
/// </summary>
public interface IHeadContent
{
	IHtmlContent Render(HttpContext context);
}
