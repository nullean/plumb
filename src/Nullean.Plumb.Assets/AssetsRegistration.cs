using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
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
		return builder;
	}

	/// <summary>Serves the embedded files. Anything that is not one of them goes on to the rest of the app.</summary>
	public static IApplicationBuilder UseAssets(this IApplicationBuilder app)
	{
		var files = Files(app.ApplicationServices);
		// static file middleware stands aside once routing has matched, and /assets/{id} of a module over an "Asset" matches every file
		// in Vite's assets folder. A file of the build beats a route with parameters; a literal route keeps its path.
		_ = app.Use((context, next) =>
		{
			if (context.GetEndpoint() is RouteEndpoint { RoutePattern.Parameters.Count: > 0 } && files.Has(context.Request))
				context.SetEndpoint(null);
			return next(context);
		});
		return app.UseStaticFiles(new StaticFileOptions
		{
			FileProvider = files.Public,
			RequestPath = files.Options.RequestPath,
			OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = files.CacheControl(context.Context.Request.Path, context.File.Name)
		});
	}

	/// <summary>
	/// Answers <c>index.html</c> to a browser that asks for a page nothing else has, so the app's own router takes over: a GET that accepts
	/// <c>text/html</c>, without a file extension, outside <see cref="AssetOptions.SpaExcludes"/>.
	/// </summary>
	public static IEndpointConventionBuilder MapSpa(this IEndpointRouteBuilder endpoints)
	{
		var files = Files(endpoints.ServiceProvider);
		var index = files.Public.GetFileInfo(Index);
		if (!index.Exists)
			throw new InvalidOperationException($"MapSpa needs an {Index}, and the frontend embedded in {files.Assembly.GetName().Name} has none.");

		var prefix = files.Options.RequestPath.Value?.TrimEnd('/') ?? "";
		var tag = new EntityTagHeaderValue($"\"{index.LastModified.UtcTicks:x}-{index.Length:x}\"");

		async Task Answer(HttpContext context)
		{
			if (!IsNavigation(context.Request, files.Options))
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			context.Response.Headers.CacheControl = "no-cache";
			await using var content = index.CreateReadStream();
			await Results
				.Stream(content, "text/html; charset=utf-8", lastModified: index.LastModified, entityTag: tag)
				.ExecuteAsync(context)
				.ConfigureAwait(false);
		}

		return endpoints.MapFallback(prefix + "/{*path:nonfile}", Answer);
	}

	private static bool IsNavigation(HttpRequest request, AssetOptions options) =>
		(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && !options.SpaExcludes.Any(request.Path.StartsWithSegments) &&
		// */* is not asking for a page: a script or a client gets its 404
		request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && a.Quality is null or > 0);

	private static FrontendFiles Files(IServiceProvider services) =>
		services.GetService<FrontendFiles>() ?? throw new InvalidOperationException("Call AddModules().AddAssets() before using the frontend's files.");
}

internal sealed class FrontendFiles
{
	private readonly HashedNames _hashed;
	private readonly FileExtensionContentTypeProvider _types = new();

	public FrontendFiles(AssetOptions options, IHostEnvironment environment)
	{
		Options = options;
		// by name rather than the entry assembly, which in a test is the test runner
		Assembly = options.Assembly ?? Assembly.Load(new AssemblyName(environment.ApplicationName));
		var embedded = new EmbeddedAssets(Assembly);
		if (embedded.IsEmpty)
			throw new InvalidOperationException(
				$"No frontend is embedded in {Assembly.GetName().Name}. Set PlumbFrontendRoot in its project, or AssetOptions.Assembly to the one that does."
			);
		Public = new PublicAssets(embedded);
		_hashed = new HashedNames(embedded);
	}

	public AssetOptions Options { get; }

	public Assembly Assembly { get; }

	public IFileProvider Public { get; }

	// whether the request is for a file that the static file middleware will serve
	public bool Has(HttpRequest request) =>
		(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && request.Path.StartsWithSegments(
			Options.RequestPath,
			out var rest
		) && rest.HasValue && _types.TryGetContentType(rest.Value, out _) && Public.GetFileInfo(rest.Value).Exists;

	public string CacheControl(PathString request, string name)
	{
		_ = request.StartsWithSegments(Options.RequestPath, out var rest);
		var path = rest.Value?.TrimStart('/') ?? name;
		return (Options.Immutable ?? _hashed.Contains)(path) ? "public, max-age=31536000, immutable" : "no-cache";
	}
}
