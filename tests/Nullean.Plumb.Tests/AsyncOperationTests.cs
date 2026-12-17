using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

public sealed class DossierService
{
	public Dossier? Find(Guid id) => new() { Id = id, Title = "d" };
}

/// <summary>A resource whose actions start jobs: the half of #124 that answers 202.</summary>
public sealed class DossierModule : Module<Dossier, Guid, DossierService>
{
	protected override void Configure(ModuleBuilder<Dossier, Guid, DossierService> f)
	{
		f.Show.Use((s, id) => s.Find(id));
		// always a job, to follow at Location
		f.Action<ExportRequest>("export").Starts(LedgerJobsKeys.Export);
		// a job nothing follows
		f.Action<Welcome>("welcome").Starts(LedgerJobsKeys.Welcome);
		// the same job, when the client prefers it; otherwise the call
		f.Action<ExportRequest>("export-now").Use((s, id, request) => new ExportFile(request.Name, 1)).Async(LedgerJobsKeys.Export);
		// a job that fails for good, to follow to its problem
		f.Action<ExportRequest>("refuse").Starts(LedgerJobsKeys.Refuse);
		// once per Idempotency-Key
		f.Action<ExportRequest>("export-once").Starts(LedgerJobsKeys.Export).Idempotent();
	}
}

public class AsyncOperationTests
{
	private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private const string Body = """{"name":"notes","rows":4}""";

	private sealed class Rig(PlumbHost host, Ledger ledger, MemoryIdempotency idempotency) : IAsyncDisposable
	{
		public PlumbHost Host => host;
		public Ledger Ledger => ledger;
		public MemoryIdempotency Idempotency => idempotency;

		public static async Task<Rig> Start(bool status = true, bool openApi = false)
		{
			var ledger = new Ledger();
			var idempotency = new MemoryIdempotency();
			var host = await PlumbHost.StartAsync(b =>
			{
				_ = b.Services.AddSingleton(ledger);
				if (openApi)
					_ = b.Services.AddOpenApi();
				_ = b.Services.AddSingleton<IIdempotencyStore>(idempotency);
				_ = b.Services.AddAuthentication("header").AddScheme<AuthenticationSchemeOptions, HeaderSignIn>("header", null);
				_ = b.Services.AddAuthorization(o => o.AddPolicy("ops", p => p.RequireUserName("root")));
				_ = b.Services.AddModules(m => m.Add<DossierModule>().Add<LedgerJobs>()).AddJson(JobJson.Default).AddJobs(o => o.Run = false);
			}, app =>
			{
				_ = app.UseAuthentication();
				_ = app.UseAuthorization();
				_ = app.MapModules();
				if (openApi)
					_ = app.MapOpenApi();
				if (status)
					_ = app.MapJobStatus("/jobs").Authorize("ops");
			});
			return new Rig(host, ledger, idempotency);
		}

		public Task<HttpResponseMessage> Send(
			HttpMethod method,
			string path,
			string? body = null,
			string? user = null,
			string accept = "application/json",
			string? key = null,
			string? prefer = null
		)
		{
			var request = new HttpRequestMessage(method, path);
			request.Headers.Accept.ParseAdd(accept);
			if (user is not null)
				request.Headers.Add("X-User", user);
			if (key is not null)
				request.Headers.Add("Idempotency-Key", key);
			if (prefer is not null)
				request.Headers.Add("Prefer", prefer);
			if (body is not null)
				request.Content = new StringContent(body, System.Text.Encoding.UTF8, MediaTypeHeaderValue.Parse("application/json"));
			return host.Client.SendAsync(request);
		}

		public Task<HttpResponseMessage> Post(string action, string body = Body, string? user = null, string? key = null, string? prefer = null) =>
			Send(HttpMethod.Post, $"/dossiers/{Id}/{action}", body, user, key: key, prefer: prefer);

		public ValueTask DisposeAsync() => host.DisposeAsync();
	}

	private static async Task<JsonElement> Json(HttpResponseMessage response) =>
		JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

	private static string RunId(string? location) => location!.Split('/')[^1];

	[Test]
	public async Task An_action_that_starts_a_job_answers_202_with_where_to_follow_it()
	{
		await using var rig = await Rig.Start();

		using var response = await rig.Post("export");

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		response.Headers.Location!.OriginalString.Should().StartWith("/jobs/");
		response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(2));
		var body = await Json(response);
		body.GetProperty("id").GetString().Should().Be(RunId(response.Headers.Location.OriginalString));
		body.GetProperty("status").GetString().Should().Be("pending");
		rig.Ledger.Log.Should().BeEmpty("the request did not wait for the work");
	}

	[Test]
	public async Task The_status_is_followed_then_redirects_to_the_result()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export");
		var location = accepted.Headers.Location!.OriginalString;

		using var waiting = await rig.Send(HttpMethod.Get, location);
		waiting.StatusCode.Should().Be(HttpStatusCode.OK);
		waiting.Headers.RetryAfter.Should().NotBeNull();
		(await Json(waiting)).GetProperty("status").GetString().Should().Be("pending");

		_ = await rig.Host.RunJobsAsync();

		using var done = await rig.Send(HttpMethod.Get, location);
		done.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		done.Headers.Location!.OriginalString.Should().Be(location + "/result");
		using var result = await rig.Send(HttpMethod.Get, location + "/result");
		result.StatusCode.Should().Be(HttpStatusCode.OK);
		var file = await Json(result);
		file.GetProperty("bytes").GetInt32().Should().Be(40);
	}

	[Test]
	public async Task A_job_with_nothing_to_follow_is_answered_202_without_a_location()
	{
		await using var rig = await Rig.Start();

		using var response = await rig.Post("welcome", """{"to":"ada@example.com"}""");
		_ = await rig.Host.RunJobsAsync();

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		response.Headers.Location.Should().BeNull();
		response.Headers.RetryAfter.Should().BeNull();
		rig.Ledger.Log.Should().Equal("welcome:ada@example.com");
	}

	[Test]
	public async Task A_client_that_prefers_async_gets_the_job_and_one_that_does_not_gets_the_call()
	{
		await using var rig = await Rig.Start();

		using var preferred = await rig.Post("export-now", prefer: "respond-async");
		using var plain = await rig.Post("export-now");

		preferred.StatusCode.Should().Be(HttpStatusCode.Accepted);
		preferred.Headers.GetValues("Preference-Applied").Should().Equal("respond-async");
		preferred.Headers.Location.Should().NotBeNull();
		plain.StatusCode.Should().Be(HttpStatusCode.OK);
		plain.Headers.Contains("Preference-Applied").Should().BeFalse();
		(await Json(plain)).GetProperty("bytes").GetInt32().Should().Be(1, "the call ran");
		(await rig.Host.RunJobsAsync()).Should().Be(1, "only the preferred request made a job");
	}

	[Test]
	public async Task Prefer_is_read_among_other_preferences()
	{
		await using var rig = await Rig.Start();

		using var response = await rig.Post("export-now", prefer: "return=minimal, respond-async; wait=5");

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
	}

	[Test]
	public async Task An_action_that_does_not_declare_a_job_ignores_the_preference()
	{
		await using var rig = await Rig.Start();

		using var response = await rig.Send(HttpMethod.Get, $"/dossiers/{Id}", prefer: "respond-async");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Headers.Contains("Preference-Applied").Should().BeFalse();
	}

	[Test]
	public async Task A_body_that_cannot_be_read_starts_no_job()
	{
		await using var rig = await Rig.Start();

		using var response = await rig.Post("export", "{not json");

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		(await rig.Host.RunJobsAsync()).Should().Be(0);
	}

	[Test]
	public async Task A_run_is_read_by_who_started_it_and_by_nobody_else()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export", user: "ada");
		var location = accepted.Headers.Location!.OriginalString;

		using var owner = await rig.Send(HttpMethod.Get, location, user: "ada");
		using var other = await rig.Send(HttpMethod.Get, location, user: "bob");
		using var nobody = await rig.Send(HttpMethod.Get, location);
		using var admin = await rig.Send(HttpMethod.Get, location, user: "root");

		owner.StatusCode.Should().Be(HttpStatusCode.OK);
		other.StatusCode.Should().Be(HttpStatusCode.NotFound, "a run of somebody else is not told to exist");
		nobody.StatusCode.Should().Be(HttpStatusCode.NotFound);
		admin.StatusCode.Should().Be(HttpStatusCode.OK, "the policy reads every run");
		using var result = await rig.Send(HttpMethod.Get, location + "/result", user: "bob");
		result.StatusCode.Should().Be(HttpStatusCode.NotFound);
		using var cancel = await rig.Send(HttpMethod.Delete, location, user: "bob");
		cancel.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_run_nobody_owns_is_read_with_its_id()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export");

		using var response = await rig.Send(HttpMethod.Get, accepted.Headers.Location!.OriginalString, user: "bob");

		response.StatusCode.Should().Be(HttpStatusCode.OK);
	}

	[Test]
	public async Task An_id_that_is_not_one_is_a_404()
	{
		await using var rig = await Rig.Start();

		using var missing = await rig.Send(HttpMethod.Get, "/jobs/nothing-like-it");
		using var badly = await rig.Send(HttpMethod.Get, "/jobs/%20%3Cscript%3E");

		missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
		badly.StatusCode.Should().Be(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task A_listing_is_of_the_runs_of_the_user_and_of_nobody_when_there_is_none()
	{
		await using var rig = await Rig.Start();
		using var a = await rig.Post("export", user: "ada");
		using var b = await rig.Post("export", user: "bob");

		using var ada = await rig.Send(HttpMethod.Get, "/jobs", user: "ada");
		using var anonymous = await rig.Send(HttpMethod.Get, "/jobs");
		using var root = await rig.Send(HttpMethod.Get, "/jobs", user: "root");

		(await Json(ada)).GetProperty("items").GetArrayLength().Should().Be(1);
		anonymous.StatusCode.Should().Be(HttpStatusCode.NotFound, "an anonymous listing would be everybody's runs");
		(await Json(root)).GetProperty("items").GetArrayLength().Should().Be(2);
	}

	[Test]
	public async Task A_run_is_cancelled_with_delete_once()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export", user: "ada");
		var location = accepted.Headers.Location!.OriginalString;

		using var cancelled = await rig.Send(HttpMethod.Delete, location, user: "ada");
		using var again = await rig.Send(HttpMethod.Delete, location, user: "ada");
		_ = await rig.Host.RunJobsAsync();
		using var status = await rig.Send(HttpMethod.Get, location, user: "ada");

		cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
		again.StatusCode.Should().Be(HttpStatusCode.Conflict);
		(await Json(status)).GetProperty("status").GetString().Should().Be("cancelled");
		rig.Ledger.Log.Should().BeEmpty();
	}

	[Test]
	public async Task A_run_that_failed_says_why_and_has_no_result()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("refuse");
		var location = accepted.Headers.Location!.OriginalString;

		_ = await rig.Host.RunJobsAsync();

		using var status = await rig.Send(HttpMethod.Get, location);
		status.StatusCode.Should().Be(HttpStatusCode.OK);
		var document = await Json(status);
		document.GetProperty("status").GetString().Should().Be("failed");
		document.GetProperty("problem").GetProperty("title").GetString().Should().Be("That name is taken.");
		document.GetProperty("links").TryGetProperty("result", out _).Should().BeFalse();
		using var result = await rig.Send(HttpMethod.Get, location + "/result");
		result.StatusCode.Should().Be(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task A_result_asked_for_too_early_is_a_409()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export");

		using var result = await rig.Send(HttpMethod.Get, accepted.Headers.Location!.OriginalString + "/result");

		result.StatusCode.Should().Be(HttpStatusCode.Conflict);
	}

	[Test]
	public async Task The_same_idempotency_key_answers_the_same_202_and_makes_one_run()
	{
		await using var rig = await Rig.Start();

		using var first = await rig.Post("export-once", key: "k1");
		using var again = await rig.Post("export-once", key: "k1");

		again.StatusCode.Should().Be(HttpStatusCode.Accepted);
		again.Headers.Location.Should().Be(first.Headers.Location);
		(await rig.Host.RunJobsAsync()).Should().Be(1);
		rig.Ledger.Log.Should().Equal("export:notes:1");
	}

	[Test]
	public async Task A_browser_is_sent_to_a_page_that_follows_the_run()
	{
		await using var rig = await Rig.Start();
		using var accepted = await rig.Post("export");
		var location = accepted.Headers.Location!.OriginalString;

		using var waiting = await rig.Send(HttpMethod.Get, location, accept: "text/html,application/xhtml+xml");
		var page = await waiting.Content.ReadAsStringAsync();
		_ = await rig.Host.RunJobsAsync();
		using var finished = await rig.Send(HttpMethod.Get, location, accept: "text/html");
		var done = await finished.Content.ReadAsStringAsync();

		waiting.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
		page.Should().Contain("hx-trigger=\"every 2s\"").And.Contain("http-equiv=\"refresh\"").And.Contain("data-status=\"pending\"");
		finished.StatusCode.Should().Be(HttpStatusCode.OK, "a browser reads the result on the page rather than being redirected to JSON");
		done.Should().NotContain("hx-trigger").And.NotContain("refresh").And.Contain("data-status=\"succeeded\"").And.Contain(location + "/result");
	}

	[Test]
	public async Task A_job_followed_without_MapJobStatus_is_an_error_that_says_what_to_add()
	{
		await using var rig = await Rig.Start(status: false);

		var act = async () => await rig.Post("export");

		(await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*MapJobStatus*");
		(await rig.Host.RunJobsAsync()).Should().Be(0, "no job was started that nobody could follow");
	}

	[Test]
	public async Task The_description_says_which_actions_answer_202()
	{
		await using var rig = await Rig.Start(openApi: true);

		using var document = JsonDocument.Parse(await rig.Host.Client.GetStringAsync("/openapi/v1.json"));
		var paths = document.RootElement.GetProperty("paths");

		string[] Responses(string action) =>
			[.. paths.GetProperty("/dossiers/{id}/" + action).GetProperty("post").GetProperty("responses").EnumerateObject().Select(r => r.Name)];

		Responses("export").Should().Contain("202").And.NotContain("200", "it always starts a job");
		Responses("welcome").Should().Contain("202");
		Responses("export-now").Should().Contain("202", "a client that prefers async gets it").And.Contain("200", "and one that does not gets the call");
		paths.EnumerateObject().Select(p => p.Name).Should().NotContain(n => n.StartsWith("/jobs"), "the status routes are not part of the app's description");
	}

	// whatever other preferences come with it, respond-async is read as a token, and nothing that only contains it counts
	[Test]
	public async Task Prefer_is_read_as_a_list_of_tokens()
	{
		await using var rig = await Rig.Start();
		string[] tokens =
		[
			"return=minimal",
			"wait=5",
			"respond-async",
			"handling=lenient",
			"respond-async; wait=10",
			"RESPOND-ASYNC",
			"respond-asyncx",
			"not-respond-async",
			" respond-async "
		];

		bool Asks(string token) => token.Split(';')[0].Trim().Equals("respond-async", StringComparison.OrdinalIgnoreCase);

		await CsCheck
			.Gen
			.Int[0, tokens.Length - 1]
			.List[1, 4]
			.SampleAsync(
				async picks =>
				{
					var header = string.Join(", ", picks.Select(i => tokens[i]));
					using var response = await rig.Post("export-now", prefer: header);
					return (response.StatusCode == HttpStatusCode.Accepted) == picks.Any(i => Asks(tokens[i]));
				},
				iter: 80
			);
	}

	[Test]
	public async Task Respond_Accepted_answers_a_hand_written_handler_with_202()
	{
		var id = JobRunId.New();
		await using var host = await PlumbHost.StartAsync(
			b => _ = b.Services.AddModules(m => m.Add<DossierModule>()).AddJson(JobJson.Default),
			app => _ = app.MapGet("/start", () => Respond.Accepted(id, "/jobs/" + id.Value))
		);

		using var response = await host.SendAsync(HttpMethod.Get, "/start");

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		response.Headers.Location!.OriginalString.Should().Be("/jobs/" + id.Value);
	}
}
