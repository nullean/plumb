using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>What <see cref="TenancyRegistration.WithTenants"/> registers: how a request says whose it is.</summary>
internal sealed record TenantResolver(Func<HttpContext, string?> Resolve);

/// <summary>Ready-made ways to say which tenant a request is for, to give to <see cref="TenancyRegistration.WithTenants"/>.</summary>
public static class TenantFrom
{
	/// <summary>
	/// The first label of the host under <paramref name="baseDomain"/>: <c>acme.example.com</c> is <c>acme</c> for <c>example.com</c>. Any other host,
	/// and the base domain itself, has no tenant.
	/// </summary>
	public static Func<HttpContext, string?> Subdomain(string baseDomain)
	{
		var suffix = "." + baseDomain.TrimStart('.');
		return context =>
		{
			var host = context.Request.Host.Host;
			if (!host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
				return null;
			var label = host[..^suffix.Length];
			return label.Length > 0 && !label.Contains('.', StringComparison.Ordinal) ? label.ToLowerInvariant() : null;
		};
	}

	/// <summary>
	/// A header, for a client or a gateway that says it. Only for an app a proxy sits in front of that sets or strips it: a header any client may send
	/// is a tenant any client may pick.
	/// </summary>
	public static Func<HttpContext, string?> Header(string name) =>
		context => context.Request.Headers[name].FirstOrDefault() is { Length: > 0 } value ? value : null;

	/// <summary>
	/// The first segment of the path, <c>/acme/widgets</c>, after <see cref="TenancyRegistration.UseTenantPath"/> has moved it into the path base. Without that middleware
	/// there is no tenant, so every request is a <c>404</c>: a mistake that is seen at once.
	/// </summary>
	public static Func<HttpContext, string?> PathPrefix() => context => context.Items.TryGetValue(TenantPathKey, out var tenant) ? tenant as string : null;

	internal static readonly object TenantPathKey = new();

	/// <summary>A claim of the signed-in user: the tenant is whose account they signed in to, which a client cannot choose.</summary>
	public static Func<HttpContext, string?> Claim(string type = "tenant") =>
		context => context.User.FindFirst(type)?.Value is { Length: > 0 } value ? value : null;
}

public static partial class TenancyRegistration
{
	// a label, as a host would have: letters, digits and dashes, not starting or ending with one
	[GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")]
	private static partial Regex Label();

	/// <summary>
	/// Tenants by the first segment of the path: <c>/acme/widgets</c> is the module's <c>/widgets</c> of tenant <c>acme</c>. The segment is moved into the path base, so routes are
	/// the module's own and every address Plumb writes (a <c>Location</c>, a link, a form's action, a feed) keeps the tenant in front. Use <see cref="TenantFrom.PathPrefix"/> as the
	/// resolver, and call this <b>before</b> <c>MapModules()</c> and after <c>UsePathBase</c> if the app has one.
	/// </summary>
	/// <param name="app">The app.</param>
	/// <param name="isTenant">
	/// Which first segments are tenants, when the app has pages of its own (<c>/docs</c>) that are nobody's: a segment that is not one is left in the path. By default any label
	/// (letters, digits and dashes, lower case) is a tenant; one that starts with <c>_</c> or <c>.</c>, like <c>/_plumb</c>, never is.
	/// </param>
	public static IApplicationBuilder UseTenantPath(this IApplicationBuilder app, Func<string, bool>? isTenant = null) =>
		app.Use(async (context, next) =>
		{
			var path = context.Request.Path;
			if (path.HasValue && path.Value.Length > 1)
			{
				var value = path.Value;
				var slash = value.IndexOf('/', 1);
				var segment = slash < 0 ? value[1..] : value[1..slash];
				if (Label().IsMatch(segment) && (isTenant?.Invoke(segment) ?? true))
				{
					var before = context.Request.PathBase;
					try
					{
						context.Request.PathBase = before.Add("/" + segment);
						context.Request.Path = slash < 0 ? "/" : value[slash..];
						context.Items[TenantFrom.TenantPathKey] = segment;
					}
					catch (InvalidOperationException)
					{
						// a path with a NUL in it (%00) cannot be assigned: it is no address of the app's, left as it came it is the 404 it would have been without this
						context.Request.PathBase = before;
						context.Request.Path = path;
					}
				}
			}
			await next(context).ConfigureAwait(false);
		});

	/// <summary>
	/// Makes the app one for several tenants. <paramref name="resolve"/> says whose a request is (<see cref="TenantFrom"/> has the usual ways); a request
	/// of a module that is nobody's is a <c>404</c>, and one that is somebody's carries it as <see cref="RequestContext.Tenant"/> to every call. What Plumb
	/// keeps for a client is kept per tenant: an <c>Idempotency-Key</c> is one tenant's, and a cached answer is never served to another.
	/// </summary>
	/// <remarks>
	/// Keeping a tenant's data apart is the service's: it gets the tenant with the request and answers <c>null</c> (a <c>404</c>, not a <c>403</c>) for
	/// what belongs to another, so that the existence of it is not given away. Nothing here reads data.
	/// </remarks>
	public static PlumbBuilder WithTenants(this PlumbBuilder builder, Func<HttpContext, string?> resolve)
	{
		_ = builder.Services.AddSingleton(new TenantResolver(resolve));
		return builder;
	}
}

internal static class Tenancy
{
	private static readonly object Key = new();

	/// <summary>Resolves the tenant of the request and keeps it for the rest of it. False when the app has tenants and this request has none.</summary>
	public static bool TryEnter(HttpContext context)
	{
		if (context.RequestServices.GetService<TenantResolver>() is not { } resolver)
			return true;
		// a call made for another request (an MCP tool) arrives with the tenant of the one that made it
		if (context.Items.ContainsKey(Key))
			return true;
		if (resolver.Resolve(context) is not { Length: > 0 } tenant)
			return false;
		context.Items[Key] = tenant;
		return true;
	}

	/// <summary>Resolves the tenant of a request for a call that is made on its behalf, and hands it to that call. False when the app has tenants and the request has none.</summary>
	public static bool Lend(HttpContext from, HttpContext to)
	{
		if (!TryEnter(from))
			return false;
		if (Of(from) is { } tenant)
			to.Items[Key] = tenant;
		return true;
	}

	public static string? Of(HttpContext context) => context.Items.TryGetValue(Key, out var tenant) ? tenant as string : null;
}
