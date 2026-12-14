using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Forwarder;

namespace Nullean.Plumb.Proxy;

/// <summary>What leaves the app with a forwarded request. By default: not the app's cookies, and not the caller's credentials.</summary>
public sealed class ForwardOptions
{
	/// <summary>Sends the request's cookies, and lets the other service set them.</summary>
	public bool Cookies { get; set; }

	/// <summary>Sends the <c>Authorization</c> header, for a service that accepts the caller's own token.</summary>
	public bool Authorization { get; set; }

	/// <summary>Turn off for callers that are not browsers, such as a webhook that posts a form.</summary>
	public bool Antiforgery { get; set; } = true;

	/// <summary>How long nothing may happen in either direction before giving up.</summary>
	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(100);

	/// <summary>The last word on the request, for instance to add the service's own credentials.</summary>
	public Func<HttpContext, HttpRequestMessage, ValueTask>? Request { get; set; }
}

// one connection pool for every route
internal sealed class ForwardingClient : IDisposable
{
	public HttpMessageInvoker Invoker { get; } = new(new SocketsHttpHandler
	{
		UseProxy = false,
		AllowAutoRedirect = false,
		UseCookies = false,
		ConnectTimeout = TimeSpan.FromSeconds(15)
	});

	public void Dispose() => Invoker.Dispose();
}

public static class Forwarding
{
	/// <summary>What <see cref="MapForward(IEndpointRouteBuilder,string,string,Action{ForwardOptions})"/> needs.</summary>
	public static IServiceCollection AddForwarding(this IServiceCollection services)
	{
		_ = services.AddHttpForwarder();
		services.TryAddSingleton<ForwardingClient>();
		return services;
	}

	/// <summary>
	/// Passes requests on to <paramref name="destination"/>, bodies streamed both ways. <c>{name}</c> in the destination takes the route value of that
	/// name, and whatever a <c>{**rest}</c> in the pattern matched is appended, with the query string.
	/// </summary>
	public static IEndpointConventionBuilder MapForward(
		this IEndpointRouteBuilder app,
		string pattern,
		string destination,
		Action<ForwardOptions>? configure = null
	) => app.MapForward(pattern, _ => destination, configure);

	/// <inheritdoc cref="MapForward(IEndpointRouteBuilder,string,string,Action{ForwardOptions})"/>
	public static IEndpointConventionBuilder MapForward(
		this IEndpointRouteBuilder app,
		string pattern,
		Func<IServiceProvider, string> destination,
		Action<ForwardOptions>? configure = null
	)
	{
		var client = app.ServiceProvider.GetService<ForwardingClient>() ??
			throw new InvalidOperationException("Forwarding is not registered: call services.AddForwarding().");
		var forwarder = app.ServiceProvider.GetRequiredService<IHttpForwarder>();
		var options = new ForwardOptions();
		configure?.Invoke(options);
		var address = destination(app.ServiceProvider).TrimEnd('/');
		var parameters = RoutePatternFactory.Parse(pattern).Parameters;
		var config = new ForwarderRequestConfig { ActivityTimeout = options.Timeout };
		var transformer = new Transformer(options);

		return app.Map(pattern, Handle);

		async Task Handle(HttpContext context)
		{
			if (options.Antiforgery && !await FromThisApp(context).ConfigureAwait(false))
			{
				var refused = Problems.BadRequest("That form was invalid or has expired.", "The token goes in a header: the body is passed on unread.");
				await Problems.WriteAsync(context, refused).ConfigureAwait(false);
				return;
			}
			if (Target(context, address, parameters) is not { } target)
			{
				await Problems.WriteAsync(context, Problems.BadRequest("That path cannot be passed on.", null)).ConfigureAwait(false);
				return;
			}
			context.Items[Transformer.Target] = target;
			var error = await forwarder.SendAsync(context, address, client.Invoker, config, transformer, context.RequestAborted).ConfigureAwait(false);
			if (error != ForwarderError.None && !context.Response.HasStarted)
				await Problems.WriteAsync(context, Problems.Of(context.Response.StatusCode, "The other service could not answer.")).ConfigureAwait(false);
		}
	}

	/// <summary>Forwards a route of this module, under its prefix and with its group's conventions.</summary>
	public static void Forward<T, TId, TService>(
		this ModuleBuilder<T, TId, TService> module,
		string pattern,
		Func<IServiceProvider, string> destination,
		Action<ForwardOptions>? configure = null,
		Action<IEndpointConventionBuilder>? endpoint = null
	) where T : class where TId : IParsable<TId> where TService : class
	{
		ArgumentNullException.ThrowIfNull(module);
		module.Routes(routes =>
		{
			var builder = routes.MapForward(pattern, destination, configure);
			endpoint?.Invoke(builder);
		});
	}

	// Only what a form on another site could send needs proof it came from this app: a POST with a form's content type.
	private static async ValueTask<bool> FromThisApp(HttpContext context)
	{
		var request = context.Request;
		var simple = string.IsNullOrEmpty(request.ContentType) || request.HasFormContentType || request.ContentType.StartsWith(
			"text/plain",
			StringComparison.OrdinalIgnoreCase
		);
		if (!HttpMethods.IsPost(request.Method) || !simple || context.RequestServices.GetService<IAntiforgery>() is not { } antiforgery)
			return true;
		// without the header the check would read the body to find the token, and the body is not ours to read
		var header = context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.HeaderName;
		return header is not null && request.Headers[header].Count > 0 && await antiforgery.IsRequestValidAsync(context).ConfigureAwait(false);
	}

	private static string? Target(HttpContext context, string address, IReadOnlyList<RoutePatternParameterPart> parameters)
	{
		var target = address;
		foreach (var parameter in parameters)
		{
			var value = context.Request.RouteValues[parameter.Name]?.ToString() ?? "";
			var segments = value.Split('/');
			// ".." would climb out of the path the destination names
			if (segments.Any(s => Uri.UnescapeDataString(s) is "." or ".." || s.Contains('\\', StringComparison.Ordinal)))
				return null;
			var escaped = string.Join('/', segments.Select(Uri.EscapeDataString));
			var placeholder = "{" + parameter.Name + "}";
			if (target.Contains(placeholder, StringComparison.Ordinal))
				target = target.Replace(placeholder, parameter.IsCatchAll ? escaped : Uri.EscapeDataString(value), StringComparison.Ordinal);
			else if (parameter.IsCatchAll && value.Length > 0)
				target += "/" + escaped;
		}
		return target + context.Request.QueryString.ToUriComponent();
	}

	private sealed class Transformer(ForwardOptions options) : HttpTransformer
	{
		public static readonly object Target = new();

		public override async ValueTask TransformRequestAsync(
			HttpContext httpContext,
			HttpRequestMessage proxyRequest,
			string destinationPrefix,
			CancellationToken cancellationToken
		)
		{
			await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken).ConfigureAwait(false);
			proxyRequest.RequestUri = new Uri((string)httpContext.Items[Target]!);
			proxyRequest.Headers.Host = null;
			if (!options.Cookies)
				_ = proxyRequest.Headers.Remove("Cookie");
			if (!options.Authorization)
				_ = proxyRequest.Headers.Remove("Authorization");
			if (httpContext.RequestServices.GetService<IOptions<AntiforgeryOptions>>()?.Value.HeaderName is { } token)
				_ = proxyRequest.Headers.Remove(token);
			if (options.Request is { } last)
				await last(httpContext, proxyRequest).ConfigureAwait(false);
		}

		public override ValueTask<bool> TransformResponseAsync(HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
		{
			// before it is copied, so cookies this app set on the response are left alone
			if (!options.Cookies)
				_ = proxyResponse?.Headers.Remove("Set-Cookie");
			return base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
		}
	}
}
