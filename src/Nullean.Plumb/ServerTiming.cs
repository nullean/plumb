using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb;

// `Server-Timing: app;dur=12.3` on a response: how long the app took to start answering, which a browser shows in its network panel.
// Always in Development; elsewhere only when the app asks (AddServerTiming), since it tells whoever reads it how busy the server is.
internal sealed class ServerTimingFilter(PlumbOptions plumb) : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use((context, pipeline) =>
			{
				if (plumb.ServerTiming || context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true)
					context.Response.OnStarting(Apply, (context.Response, Stopwatch.GetTimestamp()));
				return pipeline(context);
			});
			next(app);
		};

	private static Task Apply(object state)
	{
		var (response, started) = ((HttpResponse, long))state;
		var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
		var metric = $"app;dur={milliseconds.ToString("0.0", CultureInfo.InvariantCulture)}";
		// one the app set itself stays, with this one after it
		response.Headers.Append("Server-Timing", metric);
		return Task.CompletedTask;
	}
}

public sealed partial class PlumbBuilder
{
	/// <summary>
	/// Sends <c>Server-Timing: app;dur=…</c> in every environment: the time the app took to start answering, shown in a browser's network panel.
	/// In Development it is sent without this. Not the default elsewhere, since it tells whoever can read it how busy the server is.
	/// </summary>
	public PlumbBuilder AddServerTiming()
	{
		_options.ServerTiming = true;
		return this;
	}
}
