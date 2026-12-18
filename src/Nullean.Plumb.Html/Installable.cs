using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

/// <summary>An icon of the installed app: where it is and how big (<c>192x192</c>).</summary>
public sealed record AppIcon(string Source, string Sizes)
{
	/// <summary>The file's type, <c>image/png</c> unless it says otherwise.</summary>
	public string Type { get; init; } = "image/png";

	/// <summary>True for an icon that may be cut to a shape (a circle, a squircle) by the system.</summary>
	public bool Maskable { get; init; }
}

/// <summary>What <c>WithInstallable</c> says about the app as it appears when it is installed.</summary>
public sealed partial class InstallableOptions
{
	/// <summary>The name under the icon and in the install prompt. Required.</summary>
	public string Name { get; set; } = "";

	/// <summary>A name that fits under an icon; <see cref="Name"/> when empty.</summary>
	public string? ShortName { get; set; }

	public string? Description { get; set; }

	/// <summary>The colour of the window's frame: <c>#0b5fff</c>.</summary>
	public string ThemeColor { get; set; } = "#ffffff";

	/// <summary>The colour of the splash screen while the app starts.</summary>
	public string BackgroundColor { get; set; } = "#ffffff";

	/// <summary><c>standalone</c> (the default: no browser bars), <c>minimal-ui</c>, <c>fullscreen</c> or <c>browser</c>.</summary>
	public string Display { get; set; } = "standalone";

	/// <summary>
	/// Browsers offer to install when they have a name and icons of 192x192 and 512x512 (Chrome); Plumb cannot make those from the name, so
	/// without them the app still gets its colours and its offline page but not the prompt.
	/// </summary>
	public List<AppIcon> Icons { get; } = [];

	/// <summary>What the offline page says, as <see cref="Texts"/> would translate it by its English.</summary>
	public string OfflineMessage { get; set; } = "You are offline. Check your connection and try again.";

	[GeneratedRegex(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")]
	private static partial Regex Colour();

	[GeneratedRegex(@"^\d{2,4}x\d{2,4}$")]
	private static partial Regex Size();

	internal void Check()
	{
		if (string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsControl))
			throw new InvalidOperationException("WithInstallable needs a Name: one line, which is what the icon is called.");
		if ((ShortName is not null && ShortName.Any(char.IsControl)) || (Description is not null && Description.Any(char.IsControl)))
			throw new InvalidOperationException("The short name and the description of an installable app are one line each.");
		if (!Colour().IsMatch(ThemeColor) || !Colour().IsMatch(BackgroundColor))
			throw new InvalidOperationException("ThemeColor and BackgroundColor are colours like #0b5fff.");
		if (Display is not ("standalone" or "minimal-ui" or "fullscreen" or "browser"))
			throw new InvalidOperationException("Display is standalone, minimal-ui, fullscreen or browser.");
		foreach (var icon in Icons)
		{
			if (
				!(icon.Source.StartsWith('/') && !icon.Source.StartsWith("//", StringComparison.Ordinal)) &&
				!icon.Source.StartsWith("https://", StringComparison.Ordinal)
			)
				throw new InvalidOperationException($"The icon '{icon.Source}' is a path of the app (/icons/192.png) or an https address.");
			if (!Size().IsMatch(icon.Sizes) || icon.Source.Any(char.IsControl) || icon.Type.Any(char.IsControl))
				throw new InvalidOperationException($"The icon '{icon.Source}' has sizes like 192x192 and no line breaks in it.");
		}
	}
}

// The three small files an installable app needs, and the head that names them. A service worker has to be served from the scope it controls,
// so the worker is at the root of the app and the script that registers it is a file of its own for a policy of script-src 'self'.
// The worker caches one thing, the offline page, and answers a navigation with it when the network is not there: nothing else is kept, so a
// page is never served stale.
internal sealed class Installable(InstallableOptions options)
{
	public const string ManifestPath = "/manifest.webmanifest";
	public const string WorkerPath = "/sw.js";
	public const string RegisterPath = "/_plumb/pwa.js";
	public const string OfflinePath = "/_plumb/offline";

	private const string Register =
		"if('serviceWorker' in navigator){var s=document.currentScript;addEventListener('load',function(){navigator.serviceWorker.register(s.dataset.worker,{scope:s.dataset.scope}).catch(function(){})})}";

	public string Manifest(PathString pathBase)
	{
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream))
		{
			var start = pathBase.Add("/").Value;
			json.WriteStartObject();
			json.WriteString("name", options.Name);
			json.WriteString("short_name", options.ShortName is { Length: > 0 } ? options.ShortName : options.Name);
			if (options.Description is { Length: > 0 })
				json.WriteString("description", options.Description);
			json.WriteString("id", start);
			json.WriteString("start_url", start);
			json.WriteString("scope", start);
			json.WriteString("display", options.Display);
			json.WriteString("theme_color", options.ThemeColor);
			json.WriteString("background_color", options.BackgroundColor);
			json.WriteStartArray("icons");
			foreach (var icon in options.Icons)
			{
				json.WriteStartObject();
				json.WriteString("src", icon.Source.StartsWith('/') ? pathBase.Add(icon.Source).Value : icon.Source);
				json.WriteString("sizes", icon.Sizes);
				json.WriteString("type", icon.Type);
				if (icon.Maskable)
					json.WriteString("purpose", "maskable");
				json.WriteEndObject();
			}
			json.WriteEndArray();
			json.WriteEndObject();
		}
		return Encoding.UTF8.GetString(stream.ToArray());
	}

	// the cache is named by what the page says, so a change of message is a new cache and the old one is dropped
	public string Worker(PathString pathBase)
	{
		var offline = JavaScriptEncoder.Default.Encode(pathBase.Add(OfflinePath).Value!);
		var cache = JavaScriptEncoder.Default.Encode(
			"plumb-offline-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(options.OfflineMessage)))[..12]
		);
		return $$"""
			const CACHE = "{{cache}}";
			const OFFLINE = "{{offline}}";
			self.addEventListener("install", e => e.waitUntil(caches.open(CACHE).then(c => c.add(OFFLINE)).then(() => self.skipWaiting())));
			self.addEventListener("activate", e => e.waitUntil(caches.keys().then(keys => Promise.all(keys.filter(k => k.startsWith("plumb-offline-") && k !== CACHE).map(k => caches.delete(k)))).then(() => self.clients.claim())));
			self.addEventListener("fetch", e => {
			  if (e.request.mode !== "navigate") return;
			  e.respondWith(fetch(e.request).catch(() => caches.match(OFFLINE)));
			});
			""";
	}

	public string Offline(HttpContext context) =>
		$"<!DOCTYPE html><html lang=\"{HtmlEncoder.Default.Encode(HtmlLanguage.Of(context))}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
			$"<meta name=\"color-scheme\" content=\"light dark\"><title>{HtmlEncoder.Default.Encode(Texts.T(options.Name))}</title><style>body{{font:1.1rem/1.5 system-ui;display:grid;place-items:center;min-block-size:100vh;margin:0;padding:1rem;text-align:center}}</style></head>" +
			$"<body><main><h1>{HtmlEncoder.Default.Encode(options.Name)}</h1><p>{HtmlEncoder.Default.Encode(Texts.T(options.OfflineMessage))}</p></main></body></html>";

	public async Task Serve(HttpContext context, RequestDelegate next)
	{
		var request = context.Request;
		if (!(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) || request.Path.Value is not { } path)
		{
			await next(context).ConfigureAwait(false);
			return;
		}
		var response = context.Response;
		string? body = null;
		// this runs ahead of UsePathBase, so the base the app is under may still be at the front of the path
		var suffix = new[] { ManifestPath, WorkerPath, RegisterPath, OfflinePath }.FirstOrDefault(s => path.EndsWith(s, StringComparison.Ordinal));
		var pathBase = suffix is null ? request.PathBase : request.PathBase.Add(path[..^suffix.Length]);
		if (suffix == ManifestPath)
		{
			response.ContentType = "application/manifest+json";
			response.Headers.CacheControl = "public, max-age=3600";
			body = Manifest(pathBase);
		}
		else if (suffix == WorkerPath)
		{
			response.ContentType = "text/javascript; charset=utf-8";
			// a worker is looked for again each time, so a new one is picked up
			response.Headers.CacheControl = "no-cache";
			body = Worker(pathBase);
		}
		else if (suffix == RegisterPath)
		{
			response.ContentType = "text/javascript; charset=utf-8";
			response.Headers.CacheControl = "public, max-age=86400";
			body = Register;
		}
		else if (suffix == OfflinePath)
		{
			response.ContentType = "text/html; charset=utf-8";
			response.Headers.CacheControl = "no-cache";
			body = Offline(context);
		}
		if (body is null)
		{
			await next(context).ConfigureAwait(false);
			return;
		}
		var bytes = Encoding.UTF8.GetBytes(body);
		response.ContentLength = bytes.Length;
		if (HttpMethods.IsGet(request.Method))
			await response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
	}
}

internal sealed class InstallableFilter(Installable installable) : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use(installable.Serve);
			next(app);
		};
}

internal sealed class InstallableHead(InstallableOptions options) : IHeadContent
{
	public IHtmlContent Render(HttpContext context)
	{
		var encoder = HtmlEncoder.Default;
		var bas = context.Request.PathBase;
		return new HtmlString(
			$"<link rel=\"manifest\" href=\"{encoder.Encode(bas + Installable.ManifestPath)}\"><meta name=\"theme-color\" content=\"{encoder.Encode(options.ThemeColor)}\">" +
				$"<script src=\"{encoder.Encode(bas + Installable.RegisterPath)}\" data-worker=\"{encoder.Encode(bas + Installable.WorkerPath)}\" data-scope=\"{encoder.Encode(bas.Add("/").Value!)}\" defer></script>"
		);
	}
}
