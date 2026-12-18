using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Html;

/// <summary>The search of a property whose choices are too many to list.</summary>
public static class ChoiceSearch
{
	internal const string Path = "/_choices";

	// what one search says, however much the function behind it returns
	private const int Most = 50;

	/// <summary>
	/// Choices that are too many for a <c>&lt;select&gt;</c>: <paramref name="first"/> reads the ones the form lists to begin with (a page of them, whatever the app thinks
	/// most likely), <paramref name="find"/> the one a record has when it is not among them, and <paramref name="search"/> what a person typed. With <c>EnhanceWithHtmx()</c> a
	/// box above the select narrows it as they type; without script the select lists <paramref name="first"/>. Add <see cref="MapChoiceSearch"/> to serve the search.
	/// </summary>
	/// <param name="builder">The builder of <c>AddModules()</c>.</param>
	/// <param name="property">The property, by <c>nameof</c>.</param>
	/// <param name="first">The choices listed before anything is typed.</param>
	/// <param name="find">The choice for a key, or null when there is none.</param>
	/// <param name="search">The choices that match what was typed: at most 50 of them are used.</param>
	public static PlumbBuilder WithChoiceSearch<T>(
		this PlumbBuilder builder,
		string property,
		Func<IServiceProvider, CancellationToken, ValueTask<IReadOnlyList<Choice>>> first,
		Func<IServiceProvider, string, CancellationToken, ValueTask<Choice?>> find,
		Func<IServiceProvider, string, CancellationToken, ValueTask<IReadOnlyList<Choice>>> search
	) where T : class
	{
		_ = builder.Services.AddSingleton(new ChoiceSource(typeof(T), property, first) { Find = find, Search = search });
		return builder;
	}

	/// <summary>
	/// Serves the search of <see cref="WithChoiceSearch{T}"/> at <c>/_choices/{type}/{property}?q=</c> as the <c>&lt;option&gt;</c>s a select takes. It answers with the names of
	/// other records to whoever may ask, so add <c>.RequireAuthorization()</c> where the pages need a sign in. Nothing is searched for a property that was not registered.
	/// </summary>
	public static IEndpointConventionBuilder MapChoiceSearch(this IEndpointRouteBuilder app) =>
		app.MapGet($"{Path}/{{owner}}/{{property}}", async context =>
		{
			var owner = (string?)context.Request.RouteValues["owner"];
			var property = (string?)context.Request.RouteValues["property"];
			var services = context.RequestServices;
			var source = services.GetServices<ChoiceSource>().FirstOrDefault(s => s.Owner.Name == owner && s.Property == property && s.Search is not null);
			if (source is null)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			string? q = context.Request.Query["q"], keep = context.Request.Query["keep"];
			var found = q is { Length: > 0 and <= 100 } ? await source.Search!(services, q, context.RequestAborted).ConfigureAwait(false) : [];
			// the record's own choice stays on offer, selected, so that looking for another and giving up changes nothing
			var kept = keep is { Length: > 0 and <= 200 } && source.Find is { } find
				? await find(services, keep, context.RequestAborted).ConfigureAwait(false)
				: null;
			var options = (kept is null ? [] : new[] { kept }).Concat(found.Where(c => c.Value != kept?.Value)).Take(Most).ToList();
			context.Response.Headers.CacheControl = "private, no-store";
			context.Response.ContentType = "text/html; charset=utf-8";
			await context
				.Response
				.WriteAsync(
					"<option value=\"\"></option>" + string.Concat(
						options.Select(
							c => $"<option value=\"{Markup.Encode(c.Value)}\"{(c.Value == kept?.Value ? " selected" : "")}>{Markup.Encode(c.Label)}</option>"
						)
					),
					context.RequestAborted
				)
				.ConfigureAwait(false);
		});
}
