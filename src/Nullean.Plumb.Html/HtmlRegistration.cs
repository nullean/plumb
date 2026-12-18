using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nullean.Plumb.Html;

public static class HtmlRegistration
{
	/// <summary>The generated <c>AddHtml()</c> calls this with the views it built.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static PlumbBuilder AddHtml(this PlumbBuilder builder, Action<HtmlViews> configure)
	{
		var views = new HtmlViews();
		configure(views);
		_ = builder.Services.AddAntiforgery();
		_ = builder.Services.AddSingleton(views);
		// the default stylesheet is a file of its own, answered ahead of the app's pipeline so that nothing has to map it
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, StylesFilter>());
		// a browser's 403, 404 and 500 that would have no body get a page
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, ErrorPagesFilter>());
		_ = builder.AddRepresentation<MarkdownRepresentation>();
		_ = builder.AddRepresentation<CsvRepresentation>();
		return builder.AddRepresentation<HtmlRepresentation>();
	}

	/// <summary>
	/// Makes the forms and buttons Plumb writes use htmx, where the page loads it. Without htmx they work as they did. It also
	/// adds the validate routes.
	/// </summary>
	public static PlumbBuilder EnhanceWithHtmx(this PlumbBuilder builder, Action<HtmxOptions>? configure = null)
	{
		var options = new HtmxOptions();
		configure?.Invoke(options);
		_ = builder.Services.AddSingleton(options);
		return builder.AddValidateRoutes();
	}

	/// <summary>
	/// Says which time zone the user of a request is in, from a claim, a cookie or whatever the request has. A <see cref="DateTimeOffset"/> a form
	/// shows is then converted to it, and the date and time typed into one is read in it, so that 09:00 typed in Amsterdam is stored as
	/// 09:00+01:00 or 09:00+02:00 and not as 09:00Z. Return null for a request that does not say, which keeps the offset the value had.
	/// A time the zone skips when its clocks go forward is refused as not a valid value. A <see cref="DateTime"/> stays as it was typed.
	/// </summary>
	/// <example><c>plumb.WithTimeZone(context =&gt; context.Request.Cookies["tz"] is { } id &amp;&amp; TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null)</c></example>
	public static PlumbBuilder WithTimeZone(this PlumbBuilder builder, Func<HttpContext, TimeZoneInfo?> zone)
	{
		_ = builder.Services.AddSingleton(new FormTimeZone(zone));
		return builder;
	}

	/// <summary>
	/// The language of the pages, for the <c>lang</c> of the default layout (<c>en</c> without this): a screen reader pronounces by it and a
	/// browser offers to translate by it. Plumb's own words are English whatever this says; it is for the content of the app.
	/// </summary>
	public static PlumbBuilder WithLanguage(this PlumbBuilder builder, string language) => builder.WithLanguage(_ => language);

	/// <summary>The same, chosen for each request: from a cookie, a claim, the route or <c>Accept-Language</c>. Null is <c>en</c>.</summary>
	public static PlumbBuilder WithLanguage(this PlumbBuilder builder, Func<HttpContext, string?> language)
	{
		_ = builder.Services.AddSingleton(new HtmlLanguage(language));
		return builder;
	}

	/// <summary>
	/// Translates the words of the default pages: <c>New</c>, <c>Edit</c>, <c>Delete {0}?</c> (with the item's name where the blank is), <c>Cancel</c>,
	/// the labels of fields and the names of actions, as the English text of each. <paramref name="translate"/> gets the request and that
	/// text and returns the text in the language of the request, or null to leave it. Messages of the app's own (a rule's <c>ErrorMessage</c>) are not
	/// passed through it: they are yours to localise where they are written. Pair it with <see cref="WithLanguage(PlumbBuilder, Func{HttpContext, string?})"/>.
	/// </summary>
	public static PlumbBuilder WithTexts(this PlumbBuilder builder, Func<HttpContext, string, string?> translate)
	{
		_ = builder.Services.AddSingleton(new HtmlTexts(translate));
		return builder;
	}

	/// <summary>
	/// What a property of <typeparamref name="T"/> may be, read from wherever the app keeps it: the form shows a <c>&lt;select&gt;</c> of the labels
	/// instead of a box for a key to type, and the show and list pages the label instead of the key. It works without script. It is how a foreign key
	/// is picked: <c>WithChoices&lt;Order&gt;(nameof(Order.CustomerId), async (services, ct) =&gt; (await services.GetRequiredService&lt;CustomerStore&gt;().All(ct)).Select(c =&gt; new Choice($"{c.Id}", c.Name)).ToList())</c>.
	/// The select only offers what is there: the module still checks, in its own rules, that what arrives is one of them.
	/// </summary>
	/// <param name="builder">The builder of <c>AddModules()</c>.</param>
	/// <param name="property">The property, by <c>nameof</c>.</param>
	/// <param name="load">Runs for each page that shows the property, with the app's services; keep it cheap, or cache what it reads.</param>
	public static PlumbBuilder WithChoices<T>(
		this PlumbBuilder builder,
		string property,
		Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<Choice>>> load
	) where T : class
	{
		_ = builder.Services.AddSingleton(new ChoiceSource(typeof(T), property, load));
		return builder;
	}

	/// <summary>
	/// Makes the app installable: a web app manifest (<c>/manifest.webmanifest</c>) from <paramref name="configure"/>, a service worker (<c>/sw.js</c>)
	/// that shows an offline page when a page cannot be reached, and the <c>&lt;link rel="manifest"&gt;</c>, theme colour and registering script in the
	/// head of every page. Nothing but the offline page is cached, so a page is never served stale. Give it icons (192x192 and 512x512) for browsers to
	/// offer the install. A service worker needs HTTPS, except on <c>localhost</c>.
	/// </summary>
	public static PlumbBuilder WithInstallable(this PlumbBuilder builder, Action<InstallableOptions> configure)
	{
		var options = new InstallableOptions();
		configure(options);
		options.Check();
		var installable = new Installable(options);
		_ = builder.Services.AddSingleton<IHeadContent>(new InstallableHead(options));
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter>(new InstallableFilter(installable)));
		return builder;
	}

	/// <summary>
	/// Has a browser that supports speculation rules (Chrome, Edge) fetch the page a link leads to when the pointer rests on it, so the click
	/// is nearly instant. It is a <c>Speculation-Rules</c> header on every page and a small file Plumb serves, not an inline script, so a policy
	/// of <c>script-src 'self'</c> allows it. Links with <c>rel="nofollow"</c>, <c>data-no-prefetch</c> or <c>download</c> are left alone. Only
	/// <c>GET</c> is fetched, so it relies on a <c>GET</c> having no side effects, which a module keeps.
	/// </summary>
	public static PlumbBuilder WithPrefetch(this PlumbBuilder builder)
	{
		builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, PrefetchFilter>());
		return builder;
	}

	/// <summary>
	/// Writes none of Plumb's styles. Without this they are in the page only where there is nothing else: no <c>Common/Layout.cshtml</c>
	/// and no stylesheet from an <see cref="IHeadContent"/>, or a layout that asks with <c>@this.PlumbStyles()</c>.
	/// </summary>
	public static PlumbBuilder WithoutDefaultStyles(this PlumbBuilder builder)
	{
		_ = builder.Services.AddSingleton<NoDefaultStyles>();
		return builder;
	}
}

internal sealed class StylesFilter : IStartupFilter
{
	public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
		app =>
		{
			_ = app.Use(Styles.Serve);
			next(app);
		};
}
