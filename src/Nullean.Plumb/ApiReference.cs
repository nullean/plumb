using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Nullean.Plumb;

/// <summary>A browsable page over the OpenAPI document.</summary>
public static class ApiReference
{
	/// <summary>
	/// The Scalar build the page loads, pinned so a release of it cannot change the page. It is a script from a CDN: a host with a
	/// strict <c>Content-Security-Policy</c> needs to allow it, and one offline needs to serve a copy and say where.
	/// </summary>
	public const string DefaultScript = "https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.88.1";

	/// <summary>
	/// Maps a page at <paramref name="pattern"/> that shows the document at <paramref name="document"/> with
	/// <see href="https://scalar.com">Scalar</see>. The page is only mapped in the Development environment, unless <paramref name="always"/> is
	/// set. The page holds no inline script, so <c>script-src</c> needs only <paramref name="script"/> (Scalar also sets inline styles).
	/// </summary>
	/// <param name="app">The host.</param>
	/// <param name="pattern">Where the page is.</param>
	/// <param name="document">Where <c>MapOpenApi()</c> serves the document, as it is called from the app's <c>PathBase</c>.</param>
	/// <param name="script">The URL of Scalar's standalone script: a copy of your own, or <see cref="DefaultScript"/>.</param>
	/// <param name="always">Map the page in every environment.</param>
	public static IEndpointConventionBuilder MapApiReference(
		this IEndpointRouteBuilder app,
		string pattern = "/scalar",
		string document = "/openapi/v1.json",
		string script = DefaultScript,
		bool always = false
	)
	{
		if (!always && !app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
			return app.MapGroup(pattern);
		// a RequestDelegate, as everything Plumb maps: the delegate overloads are not trim safe
		return app.MapMethods(pattern, [HttpMethods.Get], context =>
		{
			var url = WebUtility.HtmlEncode(context.Request.PathBase + document);
			context.Response.ContentType = "text/html; charset=utf-8";
			return context.Response.WriteAsync(
				$"""
							<!doctype html>
							<html lang="en">
							<head>
							<meta charset="utf-8">
							<meta name="viewport" content="width=device-width, initial-scale=1">
							<title>API reference</title>
							</head>
							<body>
							<script id="api-reference" data-url="{url}"></script>
							<script src="{WebUtility.HtmlEncode(script)}"></script>
							</body>
							</html>
							""",
				context.RequestAborted
			);
		}).ExcludeFromDescription();
	}
}
