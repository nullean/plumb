using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Html;

[JsonSerializable(typeof(string[]))]
internal sealed partial class FlashJson : JsonSerializerContext;

// A change is answered with a redirect, so what it warned about waits in a short-lived cookie for the page that follows.
// The cookie is encrypted and signed: a page only ever shows what this app put there.
internal static class Flash
{
	private const string Cookie = "plumb.notices";
	private const int Most = 5;
	private const int Longest = 300;

	public static void Set(HttpContext context, IReadOnlyList<Violation> notices)
	{
		if (notices.Count == 0)
			return;
		// a cookie holds about 4 KB
		string[] messages = [.. notices.Take(Most).Select(n => n.Message.Length > Longest ? n.Message[..Longest] : n.Message)];
		var value = Protector(context).Protect(JsonSerializer.Serialize(messages, FlashJson.Default.StringArray));
		context.Response.Cookies.Append(Cookie, value, Options(context, TimeSpan.FromMinutes(1)));
	}

	public static IReadOnlyList<string> Take(HttpContext context)
	{
		if (!context.Request.Cookies.TryGetValue(Cookie, out var value))
			return [];
		context.Response.Cookies.Delete(Cookie, Options(context, null));
		try
		{
			return JsonSerializer.Deserialize(Protector(context).Unprotect(value), FlashJson.Default.StringArray) ?? [];
		}
		catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
		{
			return [];
		}
	}

	private static IDataProtector Protector(HttpContext context) =>
		context.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Nullean.Plumb.Notices");

	private static CookieOptions Options(HttpContext context, TimeSpan? lifetime) =>
		new()
		{
			HttpOnly = true,
			SameSite = SameSiteMode.Lax,
			Secure = context.Request.IsHttps,
			Path = context.Request.PathBase.HasValue ? context.Request.PathBase.Value : "/",
			MaxAge = lifetime,
			IsEssential = true,
		};
}
