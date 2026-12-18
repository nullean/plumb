using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Nullean.Plumb.Content;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A folder in memory that can change, and say so.</summary>
internal sealed class LiveFiles(Dictionary<string, string> files) : IFileProvider
{
	private CancellationTokenSource _changed = new();

	/// <summary>When set, reading a file fails with this.</summary>
	public Exception? Failing { get; set; }

	public int Watches { get; private set; }

	public Dictionary<string, string> Files { get; } = files;

	/// <summary>Says that something changed: whoever watched is told, once.</summary>
	public void Change()
	{
		var old = _changed;
		_changed = new CancellationTokenSource();
		old.Cancel();
	}

	public IDirectoryContents GetDirectoryContents(string subpath)
	{
		if (Failing is { } failing)
			throw failing;
		return new MemoryFiles(Files).GetDirectoryContents(subpath);
	}

	public IFileInfo GetFileInfo(string subpath) => new MemoryFiles(Files).GetFileInfo(subpath);

	public IChangeToken Watch(string filter)
	{
		Watches++;
		return new CancellationChangeToken(_changed.Token);
	}
}

public sealed class ContentReloadTests
{
	private static readonly Dictionary<string, string> Start = new()
	{
		["intro.md"] = "---\ntitle: Introduction\ndate: 2026-01-01\n---\nOld words.\n",
		["draft.md"] = "---\ntitle: Draft\ndraft: true\n---\nNot yet.\n"
	};

	private static async Task<(WebApplication App, ContentSection Section, LiveFiles Files)> Open(
		bool? reload,
		string environment = "Production",
		Dictionary<string, string>? docs = null
	)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder.Services.AddModules().AddJson().AddHtml();
		var app = builder.Build();
		var files = new LiveFiles(new Dictionary<string, string>(docs ?? Start));
		var section = app.MapContent("/docs", files, o => o.ReloadOnChange = reload);
		_ = app.MapSitemap();
		await app.StartAsync();
		return (app, section, files);
	}

	private static async Task<(HttpStatusCode Status, string Body)> Get(WebApplication app, string path, string accept = "text/html")
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd(accept);
		using var response = await app.GetTestClient().SendAsync(request);
		return (response.StatusCode, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task An_edit_a_new_file_a_removed_one_and_a_draft_made_public_are_seen_by_the_page_the_list_the_feed_and_the_sitemap()
	{
		var (app, section, files) = await Open(reload: true);
		await using var site = app;
		(await Get(app, "/docs/intro")).Body.Should().Contain("Old words.");
		(await Get(app, "/docs/draft")).Status.Should().Be(HttpStatusCode.NotFound);

		files.Files["intro.md"] = "---\ntitle: Introduction\ndate: 2026-01-01\n---\nNew words.\n";
		files.Files["added.md"] = "---\ntitle: Added\ndate: 2026-02-02\n---\nFresh.\n";
		files.Files["draft.md"] = "---\ntitle: Draft\n---\nNow public.\n";
		files.Change();

		(await Get(app, "/docs/intro")).Body.Should().Contain("New words.").And.NotContain("Old words.");
		(await Get(app, "/docs/added")).Body.Should().Contain("Fresh.");
		(await Get(app, "/docs/draft")).Body.Should().Contain("Now public.");
		(await Get(app, "/docs/")).Body.Should().Contain(">Added</a>");
		(await Get(app, "/docs/feed.atom", "application/atom+xml")).Body.Should().Contain("Added");
		(await Get(app, "/sitemap.xml", "application/xml")).Body.Should().Contain("/docs/added");
		section.Pages.Select(p => p.Slug).Should().BeEquivalentTo("intro", "added", "draft");

		_ = files.Files.Remove("added.md");
		files.Change();

		(await Get(app, "/docs/added")).Status.Should().Be(HttpStatusCode.NotFound);
		(await Get(app, "/sitemap.xml", "application/xml")).Body.Should().NotContain("/docs/added");
		section.Pages.Select(p => p.Slug).Should().BeEquivalentTo("intro", "draft");
	}

	[Test]
	public async Task Without_the_option_a_site_that_is_not_in_development_is_read_once_and_watches_nothing()
	{
		var (app, _, files) = await Open(reload: null);
		await using var site = app;

		files.Files["intro.md"] = "---\ntitle: Introduction\n---\nNew words.\n";
		files.Change();

		(await Get(app, "/docs/intro")).Body.Should().Contain("Old words.");
		files.Watches.Should().Be(0);
	}

	[Test]
	public async Task In_development_it_reloads_without_being_asked_and_can_be_turned_off()
	{
		var (app, _, files) = await Open(reload: null, environment: "Development");
		await using var site = app;
		var (off, _, offFiles) = await Open(reload: false, environment: "Development");
		await using var offSite = off;

		files.Files["intro.md"] = "---\ntitle: Introduction\n---\nNew words.\n";
		files.Change();
		offFiles.Files["intro.md"] = "---\ntitle: Introduction\n---\nNew words.\n";
		offFiles.Change();

		(await Get(app, "/docs/intro")).Body.Should().Contain("New words.");
		(await Get(off, "/docs/intro")).Body.Should().Contain("Old words.");
	}

	[Test]
	public async Task A_folder_that_cannot_be_read_keeps_the_pages_that_were_good_and_the_next_change_tries_again()
	{
		var (app, section, files) = await Open(reload: true);
		await using var site = app;

		files.Files["intro.md"] = "---\ntitle: Introduction\n---\nNew words.\n";
		files.Failing = new IOException("being written");
		files.Change();
		var during = await Get(app, "/docs/intro");
		files.Failing = null;
		files.Change();
		var after = await Get(app, "/docs/intro");

		during.Body.Should().Contain("Old words.");
		after.Body.Should().Contain("New words.");
		section.Pages.Should().ContainSingle();
	}

	[Test]
	public async Task A_reload_that_fails_for_any_reason_never_reaches_the_caller_that_told_of_the_change()
	{
		var (app, _, files) = await Open(reload: true);
		await using var site = app;

		files.Failing = new InvalidOperationException("a bug");
		var change = () => files.Change();

		// where a watcher calls from, an exception would end the process
		change.Should().NotThrow();
		(await Get(app, "/docs/intro")).Body.Should().Contain("Old words.");
	}

	[Test]
	public async Task After_any_run_of_changes_the_site_is_what_a_site_started_from_those_files_would_be()
	{
		var names = new[] { "a.md", "b.md", "guides/c.md", "d.md" };
		var bodies = Gen.OneOf(
			Gen.Const("---\ntitle: One\ndate: 2026-01-01\n---\nOne.\n"),
			Gen.Const("---\ntitle: Two\norder: 1\n---\nTwo.\n"),
			Gen.Const("---\ntitle: Gone\ndraft: true\n---\nGone.\n"),
			Gen.Const("# Heading only\n\nBody.\n")
		);

		await Gen
			.Select(Gen.Int[0, 3].Select(i => names[i]), bodies.Null(), Gen.Int[0, 2])
			.List[1, 12]
			.SampleAsync(
				async steps =>
				{
					var (app, section, files) = await Open(reload: true, docs: []);
					await using var site = app;
					foreach (var (name, body, _) in steps)
					{
						if (body is null)
							_ = files.Files.Remove(name);
						else
							files.Files[name] = body;
						files.Change();
					}
					var (fresh, freshSection, _) = await Open(reload: false, docs: files.Files);
					await using var freshSite = fresh;

					section
						.Pages
						.Select(p => (p.Slug, p.Title, p.Order, p.Date))
						.Should()
						.Equal(freshSection.Pages.Select(p => (p.Slug, p.Title, p.Order, p.Date)));
					(await Get(app, "/docs/")).Body.Should().Be((await Get(fresh, "/docs/")).Body);
					(await Get(app, "/sitemap.xml", "application/xml")).Body.Should().Be((await Get(fresh, "/sitemap.xml", "application/xml")).Body);
					(await Get(app, "/docs/feed.atom", "application/atom+xml"))
						.Status
						.Should()
						.Be((await Get(fresh, "/docs/feed.atom", "application/atom+xml")).Status);
				},
				iter: 40
			);
	}

	[Test]
	public async Task Requests_while_the_files_change_see_a_whole_site_and_never_an_error()
	{
		var (app, _, files) = await Open(reload: true);
		await using var site = app;
		using var stop = new CancellationTokenSource();
		var changing = Task.Run(() =>
		{
			for (var i = 0; !stop.IsCancellationRequested; i++)
			{
				files.Files["intro.md"] = $"---\ntitle: Introduction\n---\nVersion {i % 2}.\n";
				files.Change();
			}
		});

		for (var i = 0; i < 200; i++)
		{
			var (status, body) = await Get(app, "/docs/intro");
			status.Should().Be(HttpStatusCode.OK);
			body.Should().MatchRegex("Version [01]\\.|Old words\\.");
		}
		await stop.CancelAsync();
		await changing;
	}
}
