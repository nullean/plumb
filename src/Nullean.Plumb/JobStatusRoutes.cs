using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb;

/// <summary>What <c>MapJobStatus</c> maps, to add to: who may read every run, not only their own.</summary>
public sealed class JobStatusRoutes
{
	internal const int RetryAfterSeconds = 2;

	internal string? AdminPolicy { get; private set; }

	internal JobStatusRoutes(RouteGroupBuilder group) => Group = group;

	/// <summary>The routes, for conventions of your own (rate limits, a cache policy).</summary>
	public RouteGroupBuilder Group { get; }

	/// <summary>
	/// The users that satisfy <paramref name="policy"/> read, list and cancel every run. Everyone else reads only the runs they started: a run of
	/// somebody else is a <c>404</c>, so its existence is not told.
	/// </summary>
	public JobStatusRoutes Authorize(string policy)
	{
		AdminPolicy = policy;
		return this;
	}
}

/// <summary>The routes that follow a job a request started: the other half of <c>202 Accepted</c>.</summary>
public static class JobStatusEndpoints
{
	/// <summary>
	/// Maps the status of runs under <paramref name="prefix"/>:
	/// <list type="bullet">
	/// <item><c>GET {prefix}/{id}</c>: <c>200</c> with the status (and <c>Retry-After</c> while it goes on); a finished <c>Background</c> run answers <c>303</c> to its result; a failed one a <c>200</c> with its problem. A browser gets a page that refreshes itself.</item>
	/// <item><c>GET {prefix}/{id}/result</c>: the result, once the run succeeded.</item>
	/// <item><c>DELETE {prefix}/{id}</c>: cancels the run.</item>
	/// <item><c>GET {prefix}</c>: the runs of the signed-in user, newest first, by cursor.</item>
	/// </list>
	/// A run is read by the user who started it (the action that answered the <c>202</c> records them); anybody else gets a <c>404</c>, unless
	/// <see cref="JobStatusRoutes.Authorize"/> names a policy they satisfy. Map it where <c>Location</c> says: <paramref name="prefix"/> is the whole path
	/// from the root, as a client sees it, and the request's <c>PathBase</c> is added.
	/// </summary>
	/// <param name="app">The endpoint builder; on a route group, give the group's prefix in <paramref name="prefix"/> too.</param>
	/// <param name="prefix">Where the routes are, <c>/jobs</c> by default.</param>
	public static JobStatusRoutes MapJobStatus(this IEndpointRouteBuilder app, string prefix = "/jobs")
	{
		ArgumentNullException.ThrowIfNull(app);
		var paths = app.ServiceProvider.GetService<JobStatusPaths>() ?? throw new InvalidOperationException("MapJobStatus() needs AddJobs().");
		paths.Base = prefix.TrimEnd('/');
		var group = app.MapGroup(prefix);
		var routes = new JobStatusRoutes(group);
		// the id is read from the route values, as a module's key is: the templates are values, so the analyzer that wants a parameter for it stays quiet
		_ = group.MapGet(Item, context => Status(context, routes));
		_ = group.MapGet(ItemResult, context => Result(context, routes));
		_ = group.MapDelete(Item, context => Cancel(context, routes));
		_ = group.MapGet(Collection, context => List(context, routes));
		_ = group.WithMetadata(new ExcludeFromDescriptionAttribute());
		return routes;
	}

	private static readonly string Item = "/{id}";
	private static readonly string ItemResult = "/{id}/result";
	private static readonly string Collection = "/";

	private static string Base(HttpContext context) => context.Request.PathBase + context.RequestServices.GetRequiredService<JobStatusPaths>().Base;

	private static async Task<JobRun?> Visible(HttpContext context, JobStatusRoutes routes)
	{
		if (
			!JobRunId.TryParse(context.Request.RouteValues["id"] as string, out var id) ||
			await context.RequestServices.GetRequiredService<IJobs>().Find(id, context.RequestAborted).ConfigureAwait(false) is not { } run
		)
			return null;
		return await MayRead(context, routes, run).ConfigureAwait(false) ? run : null;
	}

	private static async Task<bool> Admin(HttpContext context, JobStatusRoutes routes) =>
		routes.AdminPolicy is { } policy && (await context
			.RequestServices
			.GetRequiredService<IAuthorizationService>()
			.AuthorizeAsync(context.User, policy)
			.ConfigureAwait(false)).Succeeded;

	// a run nobody owns (started with no user) is read by whoever holds its id, which is not guessable
	private static async Task<bool> MayRead(HttpContext context, JobStatusRoutes routes, JobRun run) =>
		run.Owner is null || run.Owner == AsyncOperations.Owner(context.User) || await Admin(context, routes).ConfigureAwait(false);

	private static Task NotFound(HttpContext context) => Problems.WriteAsync(context, Problems.Of(StatusCodes.Status404NotFound, "Not found."));

	private static async Task Status(HttpContext context, JobStatusRoutes routes)
	{
		if (await Visible(context, routes).ConfigureAwait(false) is not { } run)
		{
			await NotFound(context).ConfigureAwait(false);
			return;
		}
		var browser = AsksForPage(context.Request);
		if (!run.Status.IsFinished())
			context.Response.Headers.RetryAfter = JobStatusRoutes.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
		// a client follows to what the run made; a browser reads it on the page
		else if (run.Status == JobStatus.Succeeded && run.Result is not null && !browser)
		{
			context.Response.StatusCode = StatusCodes.Status303SeeOther;
			context.Response.Headers.Location = Base(context) + "/" + WebUtility.UrlEncode(run.Id.Value) + "/result";
			return;
		}
		if (browser)
		{
			await Page(context, run).ConfigureAwait(false);
			return;
		}
		context.Response.ContentType = "application/json; charset=utf-8";
		var body = context.Response.BodyWriter;
		using (var writer = new Utf8JsonWriter(body))
			Write(writer, context, run);
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	private static async Task Result(HttpContext context, JobStatusRoutes routes)
	{
		if (await Visible(context, routes).ConfigureAwait(false) is not { } run)
		{
			await NotFound(context).ConfigureAwait(false);
			return;
		}
		if (run.Status != JobStatus.Succeeded || run.Result is null)
		{
			var title = run.Status.IsFinished() ? "The run has no result." : "The run has not finished.";
			await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status409Conflict, title, run.Problem?.Title)).ConfigureAwait(false);
			return;
		}
		context.Response.ContentType = "application/json; charset=utf-8";
		await context.Response.WriteAsync(run.Result, context.RequestAborted).ConfigureAwait(false);
	}

	private static async Task Cancel(HttpContext context, JobStatusRoutes routes)
	{
		if (await Visible(context, routes).ConfigureAwait(false) is not { } run)
		{
			await NotFound(context).ConfigureAwait(false);
			return;
		}
		if (!await context.RequestServices.GetRequiredService<IJobs>().Cancel(run.Id, context.RequestAborted).ConfigureAwait(false))
		{
			await Problems.WriteAsync(context, Problems.Of(StatusCodes.Status409Conflict, "The run has ended already.")).ConfigureAwait(false);
			return;
		}
		context.Response.StatusCode = StatusCodes.Status204NoContent;
	}

	private static async Task List(HttpContext context, JobStatusRoutes routes)
	{
		var admin = await Admin(context, routes).ConfigureAwait(false);
		var owner = AsyncOperations.Owner(context.User);
		// who is nobody lists nothing: an anonymous listing would be everybody's runs
		if (owner is null && !admin)
		{
			await NotFound(context).ConfigureAwait(false);
			return;
		}
		var query = context.Request.Query;
		_ = int.TryParse(query["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out var limit);
		var page = await context
			.RequestServices
			.GetRequiredService<IJobs>()
			.List(
				new JobQuery(
					Job: query["job"] is { Count: > 0 } job ? job.ToString() : null,
					Status: Enum.TryParse<JobStatus>(query["status"], true, out var status) ? status : null,
					Owner: admin ? (query["owner"] is { Count: > 0 } who ? who.ToString() : null) : owner,
					Limit: limit is > 0 ? limit : 50,
					Cursor: query["cursor"] is { Count: > 0 } cursor ? cursor.ToString() : null
				),
				context.RequestAborted
			)
			.ConfigureAwait(false);
		context.Response.ContentType = "application/json; charset=utf-8";
		var body = context.Response.BodyWriter;
		using (var writer = new Utf8JsonWriter(body))
		{
			writer.WriteStartObject();
			writer.WritePropertyName("items");
			writer.WriteStartArray();
			foreach (var run in page.Items)
				Write(writer, context, run);
			writer.WriteEndArray();
			writer.WriteString("next", page.Next);
			writer.WriteEndObject();
		}
		_ = await body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	private static void Write(Utf8JsonWriter writer, HttpContext context, JobRun run)
	{
		var self = Base(context) + "/" + WebUtility.UrlEncode(run.Id.Value);
		writer.WriteStartObject();
		writer.WriteString("id", run.Id.Value);
		writer.WriteString("job", run.Job);
		writer.WriteString("status", Name(run.Status));
		writer.WriteNumber("attempt", run.Attempt);
		writer.WriteString("createdAt", run.CreatedAt);
		if (run.StartedAt is { } started)
			writer.WriteString("startedAt", started);
		if (run.FinishedAt is { } finished)
			writer.WriteString("finishedAt", finished);
		// what the job last reported: written as it was stored
		if (run.Progress is { } progress)
		{
			writer.WritePropertyName("progress");
			writer.WriteRawValue(progress);
		}
		if (run.Problem is { } problem)
		{
			writer.WriteStartObject("problem");
			writer.WriteString("title", problem.Title);
			if (problem.Detail is not null)
				writer.WriteString("detail", problem.Detail);
			writer.WriteEndObject();
		}
		writer.WriteStartObject("links");
		writer.WriteString("self", self);
		if (run.Status == JobStatus.Succeeded && run.Result is not null)
			writer.WriteString("result", self + "/result");
		writer.WriteEndObject();
		writer.WriteEndObject();
	}

	private static string Name(JobStatus status) => status.ToString().ToLowerInvariant();

	private static bool AsksForPage(HttpRequest request)
	{
		var accept = request.Headers.Accept.ToString();
		var html = accept.IndexOf("text/html", StringComparison.OrdinalIgnoreCase);
		var json = accept.IndexOf("json", StringComparison.OrdinalIgnoreCase);
		return html >= 0 && (json < 0 || html < json);
	}

	// a page a browser can wait on: htmx polls its own fragment, and a refresh does the same where there is no htmx
	private static async Task Page(HttpContext context, JobRun run)
	{
		var self = WebUtility.HtmlEncode(Base(context) + "/" + WebUtility.UrlEncode(run.Id.Value));
		var finished = run.Status.IsFinished();
		var text = WebUtility.HtmlEncode(run.Status switch
		{
			JobStatus.Succeeded => "Done.",
			JobStatus.Failed => run.Problem?.Title ?? "That did not work.",
			JobStatus.Cancelled => "Cancelled.",
			JobStatus.Retrying => "Trying again…",
			JobStatus.Running => "Working…",
			_ => "Waiting to start…"
		});
		var detail = run.Problem?.Detail is { } d ? $"<p>{WebUtility.HtmlEncode(d)}</p>" : "";
		var link = run.Status == JobStatus.Succeeded && run.Result is not null ? $"<p><a href=\"{self}/result\">The result</a></p>" : "";
		var refresh = finished ? "" : $"<meta http-equiv=\"refresh\" content=\"{JobStatusRoutes.RetryAfterSeconds}\">";
		var poll = finished ? "" : $" hx-get=\"{self}\" hx-trigger=\"every {JobStatusRoutes.RetryAfterSeconds}s\" hx-swap=\"outerHTML\"";
		context.Response.ContentType = "text/html; charset=utf-8";
		await context
			.Response
			.WriteAsync(
				$"<!doctype html><html><head><meta charset=\"utf-8\"><title>{text}</title>{refresh}</head><body><main{poll} data-status=\"{Name(run.Status)}\"><h1>{text}</h1>{detail}{link}</main></body></html>",
				context.RequestAborted
			)
			.ConfigureAwait(false);
	}
}
