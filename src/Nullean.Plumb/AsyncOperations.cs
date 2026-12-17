using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb;

/// <summary>What an action's call returns when it started a job instead of doing the work: the mapper answers it with 202.</summary>
internal sealed record JobStarted(JobRunId Id, bool Follow, bool Preferred);

/// <summary>Where the status routes of the app are, once <c>MapJobStatus</c> says: what a <c>202</c>'s <c>Location</c> is made of.</summary>
internal sealed class JobStatusPaths
{
	public string? Base { get; set; }
}

internal static class AsyncOperations
{
	/// <summary>The client asked for the work to be done in the background: <c>Prefer: respond-async</c> (RFC 7240).</summary>
	public static bool Prefers(HttpRequest request) =>
		request.Headers.TryGetValue("Prefer", out var values) && values.Any(
			v => v is not null && v.Split(',').Any(p => p.Split(';')[0].Trim().Equals("respond-async", StringComparison.OrdinalIgnoreCase))
		);

	/// <summary>Who started a run, as the status routes know them again: the signed-in user's id; null for nobody.</summary>
	public static string? Owner(ClaimsPrincipal user) =>
		user.Identity?.IsAuthenticated == true ? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.Identity.Name : null;

	public static string? StatusLocation(HttpContext context, JobStarted started)
	{
		if (!started.Follow || context.RequestServices.GetService(typeof(JobStatusPaths)) is not JobStatusPaths { Base: { } path })
			return null;
		return context.Request.PathBase + path.TrimEnd('/') + "/" + WebUtility.UrlEncode(started.Id.Value);
	}
}
