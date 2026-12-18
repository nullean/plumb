using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb.Assets;

public static class AssetsRegistration
{
	private const string Index = "index.html";

	/// <summary>Serves the frontend embedded in the application: <c>app.UseAssets()</c>, and <c>app.MapSpa()</c> for a single-page app.</summary>
	public static PlumbBuilder AddAssets(this PlumbBuilder builder, Action<AssetOptions>? configure = null)
	{
		var options = new AssetOptions();
		configure?.Invoke(options);
		_ = builder.Services.AddSingleton(options);
		_ = builder.Services.AddSingleton<FrontendFiles>();
		_ = builder.Services.AddSingleton<AssetTags>();
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHeadContent, AssetTags>(s => s.GetRequiredService<AssetTags>()));
		// an app that only adds the assets has no UseAssets to stop it, and would fail on its first page
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AssetsCheck>());
		return builder;
	}

	/// <summary>Serves the embedded files. Anything that is not one of them goes on to the rest of the app.</summary>
	public static IApplicationBuilder UseAssets(this IApplicationBuilder app)
	{
		var files = Files(app.ApplicationServices);
		// a wrong entry name should stop the app, not the first page someone asks for
		AssetsCheck.Entries(files);
		// static file middleware stands aside once routing has matched, and /assets/{id} of a module over an "Asset" matches every file
		// in Vite's assets folder. A file of the build beats a route with parameters; a literal route keeps its path.
		_ = app.Use((context, next) =>
		{
			if (context.GetEndpoint() is RouteEndpoint { RoutePattern.Parameters.Count: > 0 } && files.Has(context.Request))
				context.SetEndpoint(null);
			return next(context);
		});
		if (files.Refreshes)
			_ = app.Map(files.Options.RequestPath.Add(AssetTags.Changes), changes => changes.Run(context => Changes(context, files)));
		var precompressed = new Precompressed(files);
		_ = app.Use(async (context, next) =>
		{
			if (!await precompressed.TryServe(context).ConfigureAwait(false))
				await next(context).ConfigureAwait(false);
		});
		return app.UseStaticFiles(new StaticFileOptions
		{
			FileProvider = files.Public,
			RequestPath = files.Options.RequestPath,
			OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = files.CacheControl(context.Context.Request.Path, context.File)
		});
	}

	/// <summary>
	/// Answers <c>index.html</c> to a browser that asks for a page nothing else has, so the app's own router takes over: a GET that accepts
	/// <c>text/html</c>, without a file extension, outside <see cref="AssetOptions.SpaExcludes"/>.
	/// </summary>
	public static IEndpointConventionBuilder MapSpa(this IEndpointRouteBuilder endpoints)
	{
		var files = Files(endpoints.ServiceProvider);
		var tags = endpoints.ServiceProvider.GetRequiredService<AssetTags>();
		if (!files.Public.GetFileInfo(Index).Exists)
			throw new InvalidOperationException($"MapSpa needs an {Index}, and the frontend embedded in {files.Assembly.GetName().Name} has none.");

		async Task Answer(HttpContext context)
		{
			// read per request: a build into the output folder replaces it
			var index = files.Public.GetFileInfo(Index);
			if (!index.Exists || !IsNavigation(context.Request, files.Options))
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			context.Response.Headers.CacheControl = "no-cache";
			if (files.Refreshes)
			{
				await context.Response.WriteAsync(await WithRefresh(index, tags.Refresh(context)).ConfigureAwait(false)).ConfigureAwait(false);
				return;
			}
			var tag = new EntityTagHeaderValue($"\"{index.LastModified.UtcTicks:x}-{index.Length:x}\"");
			await using var content = index.CreateReadStream();
			await Results
				.Stream(content, "text/html; charset=utf-8", lastModified: index.LastModified, entityTag: tag)
				.ExecuteAsync(context)
				.ConfigureAwait(false);
		}

		return endpoints.MapFallback(files.Prefix + "/{*path:nonfile}", Answer);

		static async Task<string> WithRefresh(IFileInfo index, string script)
		{
			using var reader = new StreamReader(index.CreateReadStream(), Encoding.UTF8);
			var html = await reader.ReadToEndAsync().ConfigureAwait(false);
			var at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
			return at < 0 ? html + script : html.Insert(at, script);
		}
	}

	// server-sent events: the stamp of the output folder, on connecting and whenever it changes
	private static async Task Changes(HttpContext context, FrontendFiles files)
	{
		context.Response.ContentType = "text/event-stream";
		context.Response.Headers.CacheControl = "no-store";
		// an open connection would hold up a shutdown, and with it dotnet watch's restart
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(
			context.RequestAborted,
			context.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping
		);
		string? sent = null;
		string? seen = null;
		try
		{
			using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
			do
			{
				var stamp = files.DiskStamp();
				// unchanged for one tick: the build has finished writing
				if (stamp is not null && stamp != sent && (sent is null || stamp == seen))
				{
					await context.Response.WriteAsync($"data: {stamp}\n\n", stop.Token).ConfigureAwait(false);
					await context.Response.Body.FlushAsync(stop.Token).ConfigureAwait(false);
					sent = stamp;
				}
				seen = stamp;
			}
			while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false));
		}
		catch (OperationCanceledException) { }
	}

	private static bool IsNavigation(HttpRequest request, AssetOptions options) =>
		(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && !options.SpaExcludes.Any(request.Path.StartsWithSegments) &&
		// */* is not asking for a page: a script or a client gets its 404
		request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && a.Quality is null or > 0);

	private static FrontendFiles Files(IServiceProvider services) =>
		services.GetService<FrontendFiles>() ?? throw new InvalidOperationException("Call AddModules().AddAssets() before using the frontend's files.");
}

// what AddAssets was given, checked as the host starts: the build is embedded and has the entries
internal sealed class AssetsCheck(FrontendFiles files) : IHostedService
{
	public Task StartAsync(CancellationToken cancellationToken)
	{
		Entries(files);
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	// Vite's dev server serves the entries, and there is no manifest to look in
	public static void Entries(FrontendFiles files)
	{
		if (files.DevServer is not null)
			return;
		foreach (var entry in files.Options.Entries)
			_ = AssetTags.Find(files.Manifest.Chunks, entry);
	}
}
