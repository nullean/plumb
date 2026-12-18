using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

public static class WebVitalsExtensions
{
	private const long Limit = 4 * 1024;

	private static readonly string[] Known = ["LCP", "CLS", "INP", "FCP", "TTFB"];

	private static readonly Meter Meter = new("Nullean.Plumb");
	private static readonly Histogram<double> Vitals = Meter.CreateHistogram<double>(
		"plumb.web.vital",
		null,
		"Core Web Vitals that browsers measured, tagged with the metric (LCP, CLS, INP, FCP, TTFB)."
	);

	private const string Script =
		"""
		(function () {
		  var url = document.currentScript.dataset.endpoint;
		  var sent = {};
		  function send(name, value) {
		    if (sent[name] === value) return;
		    sent[name] = value;
		    navigator.sendBeacon(url, new Blob([JSON.stringify({ name: name, value: value })], { type: 'application/json' }));
		  }
		  function watch(type, name, pick) {
		    try {
		      var latest = 0;
		      new PerformanceObserver(function (list) {
		        list.getEntries().forEach(function (e) { latest = pick(latest, e); });
		      }).observe({ type: type, buffered: true, durationThreshold: 40 });
		      addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') send(name, latest); });
		    } catch (e) { }
		  }
		  watch('largest-contentful-paint', 'LCP', function (m, e) { return e.startTime; });
		  watch('layout-shift', 'CLS', function (m, e) { return e.hadRecentInput ? m : m + e.value; });
		  watch('event', 'INP', function (m, e) { return e.interactionId ? Math.max(m, e.duration) : m; });
		  var nav = performance.getEntriesByType('navigation')[0];
		  if (nav) send('TTFB', nav.responseStart);
		})();
		""";

	/// <summary>
	/// Records the Core Web Vitals that real browsers measure, with no third party: <c>POST /_plumb/vitals</c> takes
	/// <c>{"name":"LCP","value":1234}</c> and adds the value to the <c>plumb.web.vital</c> histogram tagged with the metric, and
	/// <c>GET /_plumb/vitals.js</c> is the small script that measures them and sends them as the page is left. Add
	/// <c>&lt;script src="/_plumb/vitals.js" data-endpoint="/_plumb/vitals" defer&gt;&lt;/script&gt;</c> to the pages to measure. Anyone can post to it, so it
	/// keeps nothing but the value, for one of five known metric names; anything else is a 400.
	/// </summary>
	public static IEndpointConventionBuilder MapWebVitals(this IEndpointRouteBuilder app, string pattern = "/_plumb/vitals")
	{
		var group = app.MapGroup("");
		_ = group.MapGet(pattern + ".js", context =>
		{
			context.Response.ContentType = "text/javascript; charset=utf-8";
			context.Response.Headers.CacheControl = "public, max-age=86400";
			return context.Response.WriteAsync(Script, Encoding.UTF8);
		});
		_ = group.MapMethods(pattern, [HttpMethods.Post], async context =>
		{
			if (context.Request.ContentLength is null or > Limit)
			{
				context.Response.StatusCode = StatusCodes.Status400BadRequest;
				return;
			}
			try
			{
				using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
				if (!TryRead(body.RootElement, out var name, out var value))
				{
					context.Response.StatusCode = StatusCodes.Status400BadRequest;
					return;
				}
				Vitals.Record(value, new KeyValuePair<string, object?>("metric", name));
				context.Response.StatusCode = StatusCodes.Status204NoContent;
			}
			// an InvalidOperationException is a string that is not text (a lone surrogate): valid JSON that cannot be read as a string
			catch (Exception e) when (e is JsonException or InvalidOperationException)
			{
				context.Response.StatusCode = StatusCodes.Status400BadRequest;
			}
		});
		return group.ExcludeFromDescription().DisableAntiforgery();
	}

	internal static bool TryRead(JsonElement root, out string name, out double value)
	{
		name = "";
		value = 0;
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
			return false;
		var found = Known.FirstOrDefault(k => k == n.GetString());
		if (found is null || !root.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out value))
			return false;
		name = found;
		return double.IsFinite(value) && value is >= 0 and <= 1_000_000;
	}
}
