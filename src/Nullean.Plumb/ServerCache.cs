using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

// What `f.List.Cache(...)` and `f.Show.Cache(...)` ask of ASP.NET Core's output cache: a stored answer, tagged with what it is about, so a write
// Plumb performs evicts exactly the answers it made stale (see ServerCache.Evict). Nothing is stored for a request that carries a user's
// identity, and nothing but a JSON answer is stored: a page holds the visitor's antiforgery token and their notices.
internal sealed class ModuleCachePolicy(TimeSpan lifetime, string module, bool item) : IOutputCachePolicy
{
	public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
	{
		var http = context.HttpContext;
		if (http.Features.Get<IOutputCacheFeature>() is null || !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)))
			return ValueTask.CompletedTask;
		var personal = http.Request.Headers.ContainsKey("Authorization") || http.Request.Headers.ContainsKey("Cookie") || http.User.Identity?.IsAuthenticated ==
			true;
		if (personal)
			return ValueTask.CompletedTask;
		context.EnableOutputCaching = true;
		context.AllowCacheLookup = true;
		context.AllowCacheStorage = true;
		context.AllowLocking = true;
		context.ResponseExpirationTimeSpan = lifetime;
		context.CacheVaryByRules.QueryKeys = "*";
		context.CacheVaryByRules.HeaderNames = new[] { "Accept", "HX-Request" };
		// a tenant picked by a header or a path is not in the cache's key, so it is put there
		context.CacheVaryByRules.VaryByValues["tenant"] = Tenancy.Of(http) ?? "";
		if (!item)
			context.Tags.Add(ServerCache.ListTag(module));
		else
		{
			context.Tags.Add(ServerCache.ItemsTag(module));
			if (http.Request.RouteValues["id"]?.ToString() is { } id)
				context.Tags.Add(ServerCache.ItemTag(module, id));
		}
		return ValueTask.CompletedTask;
	}

	public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

	public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
	{
		var response = context.HttpContext.Response;
		var json = response.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true;
		if (!json || response.StatusCode != StatusCodes.Status200OK || response.Headers.ContainsKey("Set-Cookie"))
			context.AllowCacheStorage = false;
		return ValueTask.CompletedTask;
	}
}

internal static class ServerCache
{
	private static int Warned;

	public static string ListTag(string module) => $"plumb:{module}:list";
	public static string ItemsTag(string module) => $"plumb:{module}:items";
	public static string ItemTag(string module, string id) => $"plumb:{module}:item:{id}";

	// said once: a cache that was asked for and does nothing is easy to miss
	public static void CheckMiddleware(HttpContext context)
	{
		if (context.Features.Get<IOutputCacheFeature>() is not null || Interlocked.Exchange(ref Warned, 1) == 1)
			return;
		context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb").LogWarning(
			"A module asks for its answers to be cached on the server (Cache), but app.UseOutputCache() was never called, so nothing is cached. Call it after UseAuthorization()."
		);
	}

	// what a change makes stale: the list, and the item it names or, for an action on the collection, every item
	public static async ValueTask Evict(HttpContext context, string module, string? id)
	{
		if (context.RequestServices.GetService<IOutputCacheStore>() is not { } store)
			return;
		await store.EvictByTagAsync(ListTag(module), CancellationToken.None).ConfigureAwait(false);
		await store.EvictByTagAsync(id is null ? ItemsTag(module) : ItemTag(module, id), CancellationToken.None).ConfigureAwait(false);
	}
}
