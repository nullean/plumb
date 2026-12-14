namespace Jot.Web.Common;

/// <summary>A cookie with the note you read last, which the layout links back to.</summary>
public static class LastRead
{
	private const string Name = "jot-last";

	public static void Remember(IResponseCookies cookies, Guid id) =>
		cookies.Append(Name, id.ToString(), new CookieOptions { HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax });

	public static Guid? Of(HttpContext context) => Guid.TryParse(context.Request.Cookies[Name], out var id) ? id : null;
}
