using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

// what each module that said f.PersonalData(...) can hand over and erase, found by app.MapPersonalData()
internal sealed class PersonalDataSources
{
	public ConcurrentQueue<PersonalDataSource> Sources { get; } = [];
}

internal sealed record PersonalDataSource(string Module, Func<HttpContext, Task<string>> Export, Func<HttpContext, Task<PersonalDataReport>> Erase);

/// <summary>What erasing one module's rows for the caller did.</summary>
internal sealed class PersonalDataReport
{
	public int Deleted { get; set; }

	public int Anonymised { get; set; }

	public List<string> Failed { get; } = [];
}

public sealed partial class ModuleBuilder<T, TId, TService>
{
	internal Func<TService, RequestContext, ValueTask<IReadOnlyList<T>>>? PersonalOwned;
	internal Func<T, T>? PersonalAnonymise;

	/// <summary>
	/// Says which rows are the caller's own, for <c>app.MapPersonalData()</c>: <paramref name="owned"/> returns what belongs to
	/// <c>request.User</c>. Erasing goes through the module's own <c>Delete</c> (so its service, the change feed and the cache run), or, when
	/// <paramref name="anonymise"/> is given, through its <c>Update</c> with the value that returns (for rows that have to stay, an invoice that keeps
	/// its number and loses its name). The anonymised value is checked against the entity's rules first.
	/// </summary>
	public void PersonalData(Func<TService, RequestContext, IReadOnlyList<T>> owned, Func<T, T>? anonymise = null) =>
		PersonalData((service, request) => ValueTask.FromResult(owned(service, request)), anonymise);

	/// <inheritdoc cref="PersonalData(Func{TService, RequestContext, IReadOnlyList{T}}, Func{T, T}?)"/>
	public void PersonalData(Func<TService, RequestContext, ValueTask<IReadOnlyList<T>>> owned, Func<T, T>? anonymise = null)
	{
		PersonalOwned = owned;
		PersonalAnonymise = anonymise;
	}
}

public static class PersonalDataExtensions
{
	/// <summary>
	/// <c>GET {pattern}/data</c> answers everything the signed-in user owns across the modules that said <c>f.PersonalData(...)</c> as one JSON
	/// object, a property for each module, as a download; <c>DELETE {pattern}</c> erases it and answers what was done for each module:
	/// <c>deleted</c>, <c>anonymised</c> and <c>failed</c> (each row that stayed, with why). Both need a signed-in user and are never cached.
	/// Erasing again finds nothing and does nothing. The account itself is yours to remove once the report is clean.
	/// </summary>
	public static RouteGroupBuilder MapPersonalData(this IEndpointRouteBuilder app, string pattern = "/me")
	{
		var group = app.MapGroup(pattern);
		_ = group.MapGet("/data", async context =>
		{
			context.Response.ContentType = "application/json; charset=utf-8";
			context.Response.Headers.CacheControl = "no-store";
			context.Response.Headers.ContentDisposition = "attachment; filename=\"my-data.json\"";
			using var stream = new MemoryStream();
			await using (var writer = new Utf8JsonWriter(stream))
			{
				writer.WriteStartObject();
				foreach (var source in Sources(context))
				{
					writer.WritePropertyName(source.Module);
					writer.WriteRawValue(await source.Export(context).ConfigureAwait(false));
				}
				writer.WriteEndObject();
			}
			await context.Response.Body.WriteAsync(stream.ToArray(), context.RequestAborted).ConfigureAwait(false);
		});
		_ = group.MapDelete("", async context =>
		{
			context.Response.ContentType = "application/json; charset=utf-8";
			context.Response.Headers.CacheControl = "no-store";
			using var stream = new MemoryStream();
			await using (var writer = new Utf8JsonWriter(stream))
			{
				writer.WriteStartObject();
				foreach (var source in Sources(context))
				{
					var report = await source.Erase(context).ConfigureAwait(false);
					writer.WriteStartObject(source.Module);
					writer.WriteNumber("deleted", report.Deleted);
					writer.WriteNumber("anonymised", report.Anonymised);
					writer.WriteStartArray("failed");
					foreach (var failure in report.Failed)
						writer.WriteStringValue(failure);
					writer.WriteEndArray();
					writer.WriteEndObject();
				}
				writer.WriteEndObject();
			}
			await context.Response.Body.WriteAsync(stream.ToArray(), context.RequestAborted).ConfigureAwait(false);
		});
		_ = group.RequireAuthorization();
		_ = group.ExcludeFromDescription();
		return group;
	}

	private static IEnumerable<PersonalDataSource> Sources(HttpContext context) =>
		context.RequestServices.GetRequiredService<PersonalDataSources>().Sources.OrderBy(s => s.Module, StringComparer.Ordinal);
}
