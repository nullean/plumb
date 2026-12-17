using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb;

/// <summary>
/// The response headers every production site is expected to send, and what they say. Set a property to <c>null</c> (or
/// <see cref="Nosniff"/> to <c>false</c>) to leave that header out. A header the app or an endpoint has set itself is never replaced.
/// </summary>
public sealed class SecurityHeadersOptions
{
	/// <summary><c>X-Content-Type-Options: nosniff</c>. On by default.</summary>
	public bool Nosniff { get; set; } = true;

	/// <summary>The <c>Referrer-Policy</c>. A page keeps its address from other sites' logs, and a same-site link still sends it all.</summary>
	public string? ReferrerPolicy { get; set; } = "strict-origin-when-cross-origin";

	/// <summary>
	/// The <c>frame-ancestors</c> source list of a <c>Content-Security-Policy</c> that has nothing else in it: who may put the page in a frame.
	/// An app that writes its own <c>Content-Security-Policy</c> sets this to <c>null</c> and adds <c>frame-ancestors</c> there.
	/// </summary>
	public string? FrameAncestors { get; set; } = "'self'";

	/// <summary>
	/// How long a browser remembers to use HTTPS only (<c>Strict-Transport-Security</c>). Sent on a request that arrived over HTTPS, and not
	/// in Development: a browser would remember it for <c>localhost</c> too. <c>null</c> sends none.
	/// </summary>
	public TimeSpan? Hsts { get; set; } = TimeSpan.FromDays(365);

	/// <summary>Adds <c>includeSubDomains</c> to HSTS. Off, since it commits every subdomain to HTTPS.</summary>
	public bool HstsIncludeSubDomains { get; set; }

	/// <summary>Adds <c>preload</c> to HSTS. Off: it is a request to be put in browsers' lists, which is hard to take back.</summary>
	public bool HstsPreload { get; set; }

	internal List<KeyValuePair<string, string>> Extra { get; } = [];

	/// <summary>A header of your own, sent with the others (<c>Permissions-Policy</c>, <c>Cross-Origin-Opener-Policy</c>).</summary>
	public SecurityHeadersOptions Header(string name, string value)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(value);
		_ = Extra.RemoveAll(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
		Extra.Add(new(name, value));
		return this;
	}

	internal IReadOnlyList<KeyValuePair<string, string>> For(bool https, bool development)
	{
		var headers = new List<KeyValuePair<string, string>>();
		if (Nosniff)
			headers.Add(new("X-Content-Type-Options", "nosniff"));
		if (!string.IsNullOrWhiteSpace(ReferrerPolicy))
			headers.Add(new("Referrer-Policy", ReferrerPolicy));
		if (!string.IsNullOrWhiteSpace(FrameAncestors))
			headers.Add(new("Content-Security-Policy", $"frame-ancestors {FrameAncestors}"));
		if (Hsts is { } age && https && !development)
		{
			var value = $"max-age={(long)age.TotalSeconds}" + (HstsIncludeSubDomains ? "; includeSubDomains" : "") + (HstsPreload ? "; preload" : "");
			headers.Add(new("Strict-Transport-Security", value));
		}
		headers.AddRange(Extra);
		return headers;
	}
}

internal sealed class SecurityHeadersFilter(PlumbOptions plumb) : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			if (!plumb.SecurityHeadersOn)
			{
				next(app);
				return;
			}
			var options = plumb.SecurityHeaders;
			_ = app.Use((context, pipeline) =>
			{
				var development = context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true;
				var headers = options.For(context.Request.IsHttps, development);
				if (headers.Count > 0)
					context.Response.OnStarting(Apply, (context.Response, headers));
				return pipeline(context);
			});
			next(app);
		};

	private static Task Apply(object state)
	{
		var (response, headers) = ((HttpResponse, IReadOnlyList<KeyValuePair<string, string>>))state;
		foreach (var (name, value) in headers)
			_ = response.Headers.TryAdd(name, value);
		return Task.CompletedTask;
	}
}

public sealed partial class PlumbBuilder
{
	/// <summary>
	/// The security headers are on without this call: <c>X-Content-Type-Options: nosniff</c>, a conservative <c>Referrer-Policy</c>,
	/// <c>frame-ancestors 'self'</c> and, over HTTPS outside Development, <c>Strict-Transport-Security</c>, on every response. Call it to change
	/// or leave out one of them; a header a response already has is kept.
	/// </summary>
	public PlumbBuilder AddSecurityHeaders(Action<SecurityHeadersOptions>? configure = null)
	{
		_options.SecurityHeadersOn = true;
		configure?.Invoke(_options.SecurityHeaders);
		return this;
	}

	/// <summary>Sends none of them: for an app whose proxy or gateway owns these headers.</summary>
	public PlumbBuilder WithoutSecurityHeaders()
	{
		_options.SecurityHeadersOn = false;
		return this;
	}
}
