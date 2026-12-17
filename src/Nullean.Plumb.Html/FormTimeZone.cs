using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

/// <summary>What <see cref="HtmlRegistration.WithTimeZone"/> registers: which time zone the user of this request is in.</summary>
internal sealed class FormTimeZone(Func<HttpContext, TimeZoneInfo?> resolve)
{
	// the generated readers and the functions that show a value take no request, so the zone of the one being answered is ambient
	private static readonly AsyncLocal<TimeZoneInfo?> Current = new();

	/// <summary>The time zone a <see cref="DateTimeOffset"/> is typed and shown in, or null where none was asked for: the offset the value had.</summary>
	internal static TimeZoneInfo? Zone => Current.Value;

	internal Scope Enter(HttpContext context)
	{
		var before = Current.Value;
		Current.Value = resolve(context);
		return new Scope(before);
	}

	internal readonly struct Scope(TimeZoneInfo? before) : IDisposable
	{
		public void Dispose() => Current.Value = before;
	}
}
