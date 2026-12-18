using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Html;

// registered by WithoutDefaultStyles()
internal sealed class NoDefaultStyles;

// Enough that an app with no stylesheet of its own reads well. All of it is in a layer, so any rule outside one wins however
// weak its selector is.
internal static class Styles
{
	private const string Css =
		"""
		@layer plumb {
		:root { color-scheme: light dark; --plumb-line: light-dark(#d5d9e0, #3a3f4b); --plumb-soft: light-dark(#f4f5f7, #23262d);
			--plumb-accent: light-dark(#2457d6, #8fb0ff); --plumb-bad: light-dark(#a8201a, #ff9b95); }
		*, *::before, *::after { box-sizing: border-box; }
		body { font: 16px/1.5 system-ui, sans-serif; max-inline-size: 46rem; margin-block: 2rem; margin-inline: auto; padding-inline: 1rem; }
		h1 { font-size: 1.6rem; line-height: 1.2; }
		h1, h2, h3, legend { text-wrap: balance; }
		p { text-wrap: pretty; }
		a { color: var(--plumb-accent); }
		nav { display: flex; gap: 1rem; flex-wrap: wrap; border-bottom: 1px solid var(--plumb-line); padding-bottom: .75rem; }
		label { display: block; font-weight: 600; margin-bottom: .25rem; }
		input, select, textarea, button, .btn { font: inherit; }
		input:not([type=checkbox], [type=radio], [type=range], [type=hidden], [type=submit]), select, textarea {
			display: block; width: 100%; padding: .4rem .6rem; border: 1px solid var(--plumb-line); border-radius: .375rem;
			background: Field; color: FieldText; }
		input[type=range] { width: 100%; accent-color: var(--plumb-accent); }
		p:has(> input[type=checkbox]) > label { display: inline; margin-inline-end: .5rem; }
		input[aria-invalid=true]:has(~ .field-error:not(:empty)), select[aria-invalid=true]:has(~ .field-error:not(:empty)),
		textarea[aria-invalid=true]:has(~ .field-error:not(:empty)) { border-color: var(--plumb-bad); }
		input:user-invalid, select:user-invalid, textarea:user-invalid { border-color: var(--plumb-bad); }
		textarea { field-sizing: content; min-block-size: 5lh; }
		fieldset { border: 1px solid var(--plumb-line); border-radius: .5rem; margin-block: 1rem; padding-block: .5rem; padding-inline: 1rem; }
		.choices label { display: block; font-weight: normal; margin: 0; }
		legend { font-weight: 600; padding-inline: .25rem; }
		.row { border-bottom: 1px solid var(--plumb-line); margin-bottom: .75rem; padding-bottom: .75rem; }
		button, .btn { display: inline-block; padding: .35rem .9rem; border: 1px solid var(--plumb-line); border-radius: .375rem;
			background: var(--plumb-soft); color: inherit; text-decoration: none; cursor: pointer; }
		button:hover, .btn:hover { border-color: var(--plumb-accent); }
		button:disabled { opacity: .6; cursor: default; }
		.btn-danger { color: var(--plumb-bad); }
		.actions { display: flex; flex-wrap: wrap; gap: .5rem; align-items: center; margin: 1rem 0; }
		.inline { display: inline; margin: 0; }
		table { width: 100%; border-collapse: collapse; }
		th, td { text-align: start; padding-block: .5rem; padding-inline: 0 .75rem; border-bottom: 1px solid var(--plumb-line); vertical-align: middle; }
		dt { font-weight: 600; }
		dd { margin: 0 0 .75rem; }
		.field-error { display: block; color: var(--plumb-bad); margin: .25rem 0 0; font-size: .9rem; }
		.field-help { display: block; opacity: .75; margin: .25rem 0 0; font-size: .9rem; }
		.field-error:empty, .form-errors:empty, .notices:empty { display: none; }
		.notices { background: var(--plumb-soft); border-inline-start: 3px solid var(--plumb-accent); border-radius: .375rem; padding-block: 0; padding-inline: 1rem; margin-block: 1rem; }
		.notices-error { border-inline-start-color: var(--plumb-bad); }
		.empty { opacity: .7; }
		.search { display: flex; flex-wrap: wrap; gap: .5rem 1rem; align-items: center; margin: 1rem 0; }
		.search label { margin: 0; }
		.search input:not([type=checkbox]), .search select { width: auto; }
		th a { color: inherit; text-decoration: none; }
		th a:hover { text-decoration: underline; }
		.pager { display: flex; flex-wrap: wrap; gap: .25rem .75rem; align-items: center; margin: 1rem 0; }
		.pager [aria-current] { font-weight: 600; }
		[data-plumb-more] td, [data-plumb-more]:is(li, div) { text-align: center; }
		pre { overflow-x: auto; padding: .75rem 1rem; background: var(--plumb-soft); border-radius: .375rem; }
		code { font: .9em ui-monospace, SFMono-Regular, Menlo, monospace; }
		.tok-comment { color: light-dark(#5f6b7a, #8b95a5); font-style: italic; }
		.tok-string { color: light-dark(#0b6b3a, #8fd6a8); }
		.tok-number { color: light-dark(#9a4a00, #f0b36b); }
		.tok-keyword { color: light-dark(#7a2ea8, #c9a0ff); }
		[hidden] { display: none; }
		.visually-hidden { position: absolute; inline-size: 1px; block-size: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
		[popover] { border: 1px solid var(--plumb-line); border-radius: .5rem; padding-block: 1rem; padding-inline: 1.5rem; background: Canvas; color: CanvasText; max-inline-size: min(30rem, 90vw); }
		[popover].menu { padding-block: .25rem; padding-inline: 0; min-inline-size: 10rem; }
		.menu ul { list-style: none; margin: 0; padding: 0; }
		.menu a, .menu .btn-link { display: block; inline-size: 100%; padding-block: .4rem; padding-inline: 1rem; text-align: start; text-decoration: none; background: none; border: 0; font: inherit; color: inherit; cursor: pointer; }
		.menu a:hover, .menu .btn-link:hover { background: light-dark(rgb(0 0 0 / .06), rgb(255 255 255 / .1)); }
		[popover]::backdrop { background: light-dark(rgb(0 0 0 / .25), rgb(0 0 0 / .5)); }
		[popover] h2 { margin-block-start: 0; font-size: 1.2rem; }
		@media (prefers-reduced-motion: reduce) {
			*, *::before, *::after { animation-duration: .01ms !important; animation-iteration-count: 1 !important; transition-duration: .01ms !important; scroll-behavior: auto !important; }
		}
		@media (forced-colors: active) {
			input, select, textarea, button, .btn, fieldset { border-color: ButtonText; }
			:focus-visible { outline: 2px solid Highlight; outline-offset: 2px; }
		}
		}
		@media (prefers-reduced-motion: no-preference) { @view-transition { navigation: auto; } }
		""";

	// The sheet is served from its own address, named after a hash of it, so a strict policy (style-src 'self') allows it and a
	// browser keeps it for good: a changed sheet is a new address.
	private static readonly byte[] Bytes = Encoding.UTF8.GetBytes(Css);

	private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Bytes))[..16];

	public static string Path { get; } = $"/_plumb/styles.{Hash}.css";

	public static IHtmlContent Link(HttpContext? context) =>
		new HtmlString($"<link rel=\"stylesheet\" href=\"{HtmlEncoder.Default.Encode(context?.Request.PathBase.Add(Path).ToUriComponent() ?? Path)}\">");

	/// <summary>Answers a request for the sheet; anything else goes on.</summary>
	public static Task Serve(HttpContext context, RequestDelegate next)
	{
		var request = context.Request;
		var asked = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
		// the app's own path base may or may not have been taken off yet
		if (!asked || request.Path.Value is not { } path || !path.EndsWith(Path, StringComparison.Ordinal))
			return next(context);
		var response = context.Response;
		response.ContentType = "text/css; charset=utf-8";
		response.Headers.CacheControl = "public, max-age=31536000, immutable";
		response.Headers.ETag = $"\"{Hash}\"";
		response.ContentLength = Bytes.Length;
		return HttpMethods.IsHead(request.Method) ? Task.CompletedTask : response.Body.WriteAsync(Bytes, context.RequestAborted).AsTask();
	}

	/// <summary>Whether what is already in the head brings styles of its own.</summary>
	public static bool Present(IHtmlContent head)
	{
		using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
		head.WriteTo(text, HtmlEncoder.Default);
		var html = text.ToString();
		return html.Contains("stylesheet", StringComparison.OrdinalIgnoreCase) || html.Contains("<style", StringComparison.OrdinalIgnoreCase);
	}
}
