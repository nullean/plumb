using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nullean.Plumb;

internal sealed class CompressionFilter : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			// first, so it sees what everything after it writes
			_ = app.UseResponseCompression();
			next(app);
		};
}

public sealed partial class PlumbBuilder
{
	/// <summary>
	/// Compresses JSON, HTML, problems and markdown answers with Brotli or gzip, by <c>Accept-Encoding</c>, with <c>Vary: Accept-Encoding</c>.
	/// Not on by default: behind a proxy or a CDN that compresses (most deployments) doing it twice only costs CPU, and ASP.NET Core leaves
	/// it off over HTTPS because compressing a secret next to text an attacker can make the page repeat (BREACH) can leak it. Plumb turns it on
	/// over HTTPS too, which is safe for what it writes: antiforgery tokens are different on every response and a JSON API holds no such
	/// mix. A route that does hold one sets <c>Cache-Control: no-transform</c> or its own <c>Content-Encoding</c>, which is left alone.
	/// Server-sent events are not compressed, since a stream that is buffered is not a stream.
	/// </summary>
	public PlumbBuilder AddCompression()
	{
		_ = Services.AddResponseCompression(options =>
		{
			options.EnableForHttps = true;
			options.MimeTypes =
			[
				.. ResponseCompressionDefaults.MimeTypes,
				"application/problem+json",
				"application/merge-patch+json",
				"text/markdown",
				"application/atom+xml"
			];
		});
		Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, CompressionFilter>());
		return this;
	}
}
