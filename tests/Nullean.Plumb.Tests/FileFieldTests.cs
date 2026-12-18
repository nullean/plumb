using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>A property that is a file: an input on the record's own form, kept by a store, served back as a download.</summary>
public sealed class FileFieldTests
{
	private static string NewFolder() => Path.Combine(Path.GetTempPath(), $"files-{Guid.NewGuid():N}");

	private static Task<PlumbHost> Start(string? folder = null, Action<Html.FileOptions>? configure = null) =>
		PlumbHost.StartAsync(builder =>
		{
			Host.Services(builder);
			_ = builder.Services.AddModules().AddJson().AddHtml().WithFiles(folder ?? NewFolder(), configure);
		}, app =>
		{
			app.MapModules();
			_ = app.MapFiles();
		});

	private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

	[Test]
	public async Task The_form_has_a_file_input_and_posts_as_multipart()
	{
		await using var host = await Start();

		var html = await host.PageAsync("/snapshots/new");

		html.Should().MatchRegex("<form[^>]*enctype=\"multipart/form-data\"");
		html.Should().MatchRegex("<input[^>]*type=\"file\"[^>]*name=\"Photo\"|<input[^>]*name=\"Photo\"[^>]*type=\"file\"");
	}

	[Test]
	public async Task A_form_without_a_file_property_is_not_multipart()
	{
		await using var host = await Start();

		var html = await host.PageAsync("/stones/new");

		html.Should().NotContain("multipart/form-data");
	}

	[Test]
	public async Task A_file_that_is_chosen_is_kept_and_the_page_of_the_record_links_to_it()
	{
		await using var host = await Start();

		var post = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Dawn")], ("Photo", "dawn.png", "image/png", Bytes("PNGDATA")));
		var show = await host.PageAsync(post.Location!.ToString());
		var link = System.Text.RegularExpressions.Regex.Match(show, "<a href=\"(/files/[0-9a-f]{32})\">dawn.png</a>");
		using var download = await host.SendAsync(HttpMethod.Get, link.Groups[1].Value, accept: "*/*");
		using var json = await host.SendAsync(HttpMethod.Get, post.Location.ToString());

		post.Status.Should().Be(HttpStatusCode.SeeOther);
		link.Success.Should().BeTrue();
		download.StatusCode.Should().Be(HttpStatusCode.OK);
		(await download.Content.ReadAsStringAsync()).Should().Be("PNGDATA");
		download.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
		download.Content.Headers.ContentDisposition.FileNameStar.Should().Be("dawn.png");
		download.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
		download.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
		download.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("sandbox");
		(await json.Content.ReadAsStringAsync())
			.Should()
			.Contain("\"fileName\":\"dawn.png\"")
			.And
			.Contain("\"length\":7")
			.And
			.Contain("\"contentType\":\"image/png\"");
	}

	[Test]
	public async Task Editing_without_choosing_a_file_keeps_the_one_there_was_and_choosing_one_replaces_it()
	{
		await using var host = await Start();
		var made = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Dawn")], ("Photo", "a.txt", "text/plain", Bytes("first")));
		var path = made.Location!.ToString();

		var form = await host.PageAsync($"{path}/edit");
		var kept = await host.PostFilesAsync(path, $"{path}/edit", [("Title", "Dusk")]);
		var shown = await host.PageAsync(path);
		var replaced = await host.PostFilesAsync(path, $"{path}/edit", [("Title", "Dusk")], ("Photo", "b.txt", "text/plain", Bytes("second")));
		var now = await host.PageAsync(path);

		form.Should().Contain("<span class=\"current-file\">a.txt</span>");
		kept.Status.Should().Be(HttpStatusCode.SeeOther);
		shown.Should().Contain(">a.txt</a>").And.Contain("Dusk");
		replaced.Status.Should().Be(HttpStatusCode.SeeOther);
		now.Should().Contain(">b.txt</a>").And.NotContain(">a.txt</a>");
	}

	private static string[] Held(string folder) =>
		[.. Directory.GetFiles(folder).Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)).Select(Path.GetFileName)!];

	[Test]
	public async Task The_file_a_successful_edit_replaced_is_removed_and_the_new_one_is_kept()
	{
		var folder = NewFolder();
		await using var host = await Start(folder);
		var made = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Dawn")], ("Photo", "a.txt", "text/plain", Bytes("first")));
		var path = made.Location!.ToString();
		var before = Held(folder);

		var kept = await host.PostFilesAsync(path, $"{path}/edit", [("Title", "Dusk")]);
		var heldAfterNoFile = Held(folder);
		var replaced = await host.PostFilesAsync(path, $"{path}/edit", [("Title", "Dusk")], ("Photo", "b.txt", "text/plain", Bytes("second")));

		before.Should().ContainSingle();
		kept.Status.Should().Be(HttpStatusCode.SeeOther);
		heldAfterNoFile.Should().Equal(before);
		replaced.Status.Should().Be(HttpStatusCode.SeeOther);
		var held = Held(folder);
		held.Should().ContainSingle().Which.Should().NotBe(before[0]);
		Directory.GetFiles(folder, "*.meta").Should().ContainSingle();
	}

	[Test]
	public async Task A_file_sent_with_a_form_that_is_refused_is_not_kept()
	{
		var folder = NewFolder();
		await using var host = await Start(folder);

		var refused = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "")], ("Photo", "a.txt", "text/plain", Bytes("never")));
		var made = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Dawn")], ("Photo", "b.txt", "text/plain", Bytes("kept")));
		var path = made.Location!.ToString();
		var heldBefore = Held(folder);
		var refusedEdit = await host.PostFilesAsync(path, $"{path}/edit", [("Title", "")], ("Photo", "c.txt", "text/plain", Bytes("never either")));

		refused.Status.Should().NotBe(HttpStatusCode.SeeOther);
		refusedEdit.Status.Should().NotBe(HttpStatusCode.SeeOther);
		heldBefore.Should().ContainSingle();
		// the refused edit neither kept its file nor took away the one the record has
		Held(folder).Should().Equal(heldBefore);
		(await host.PageAsync(path)).Should().Contain(">b.txt</a>");
	}

	[Test]
	public async Task The_folder_store_deletes_what_it_made_and_nothing_else()
	{
		var folder = NewFolder();
		var store = new LocalFileStore(folder);
		var outside = Path.Combine(Path.GetTempPath(), $"outside-{Guid.NewGuid():N}");
		await File.WriteAllTextAsync(outside, "outside");
		using var content = new MemoryStream(Bytes("x"));
		var made = await store.SaveAsync(content, "x.txt", "text/plain", CancellationToken.None);

		await store.DeleteAsync($"../{Path.GetFileName(outside)}", CancellationToken.None);
		await store.DeleteAsync("not-a-key", CancellationToken.None);
		var survived = File.Exists(outside) && await store.OpenAsync(made.Key, CancellationToken.None) is not null;
		await store.DeleteAsync(made.Key, CancellationToken.None);
		await store.DeleteAsync(made.Key, CancellationToken.None);

		survived.Should().BeTrue();
		(await store.OpenAsync(made.Key, CancellationToken.None)).Should().BeNull();
		Directory.GetFiles(folder).Should().BeEmpty();
	}

	[Test]
	public async Task A_file_over_the_limit_is_a_413_and_nothing_is_kept()
	{
		var folder = NewFolder();
		await using var host = await Start(folder, o => o.MaxBytes = 10);

		var post = await host.PostFilesAsync(
			"/snapshots",
			"/snapshots/new",
			[("Title", "Big")],
			("Photo", "big.bin", "application/octet-stream", new byte[11])
		);
		var ok = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Fits")], ("Photo", "ok.bin", "application/octet-stream", new byte[10]));

		post.Status.Should().Be(HttpStatusCode.RequestEntityTooLarge);
		ok.Status.Should().Be(HttpStatusCode.SeeOther);
		Directory.GetFiles(folder).Where(f => !f.EndsWith(".meta", StringComparison.Ordinal)).Should().ContainSingle();
	}

	[Test]
	public async Task A_required_file_is_asked_for_and_refused_when_missing()
	{
		await using var host = await Start();

		var form = await host.PageAsync("/passports/new");
		var missing = await host.PostFilesAsync("/passports", "/passports/new", [("Name", "Ada")]);
		var given = await host.PostFilesAsync("/passports", "/passports/new", [("Name", "Ada")], ("Scan", "s.pdf", "application/pdf", Bytes("%PDF")));

		form.Should().MatchRegex("<input[^>]*type=\"file\"[^>]*required|<input[^>]*required[^>]*type=\"file\"");
		missing.Status.Should().NotBe(HttpStatusCode.SeeOther);
		missing.Errors.Should().ContainKey("scan");
		given.Status.Should().Be(HttpStatusCode.SeeOther);
	}

	[Test]
	public async Task A_file_posted_under_a_name_that_is_not_a_file_field_is_not_kept()
	{
		var folder = NewFolder();
		await using var host = await Start(folder);

		var post = await host.PostFilesAsync(
			"/snapshots",
			"/snapshots/new",
			[("Title", "Sneaky")],
			("Title", "t.txt", "text/plain", Bytes("x")),
			("Other", "o.txt", "text/plain", Bytes("y"))
		);

		post.Status.Should().Be(HttpStatusCode.SeeOther);
		Directory.GetFiles(folder).Should().BeEmpty();
	}

	[Test]
	public async Task A_text_field_cannot_say_which_file_a_record_has()
	{
		await using var host = await Start();
		var made = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Mine")], ("Photo", "mine.txt", "text/plain", Bytes("secret")));
		var mineKey = System.Text.RegularExpressions.Regex.Match(await host.PageAsync(made.Location!.ToString()), "/files/([0-9a-f]{32})").Groups[1].Value;

		var forged = await host.PostFilesAsync(
			"/snapshots",
			"/snapshots/new",
			[("Title", "Forged"), ("Photo", $"{mineKey}|mine.txt|text/plain|6"), ("Photo.Key", mineKey)]
		);
		var page = await host.PageAsync(forged.Location!.ToString());

		page.Should().NotContain(mineKey);
	}

	[Test]
	public async Task A_download_by_a_key_that_is_not_one_is_a_404_and_never_leaves_the_folder()
	{
		var folder = NewFolder();
		await using var host = await Start(folder);
		await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "outside-secret.txt"), "outside");

		foreach (var key in new[] { "nothing", "..%2F..%2Foutside-secret.txt", "%2e%2e%2foutside-secret.txt", new string('a', 32), "../x" })
		{
			using var response = await host.SendAsync(HttpMethod.Get, $"/files/{key}", accept: "*/*");
			response.StatusCode.Should().Be(HttpStatusCode.NotFound, key);
		}
	}

	[Test]
	public async Task The_folder_store_opens_only_keys_it_made_whatever_a_caller_asks_for()
	{
		var folder = NewFolder();
		var store = new LocalFileStore(folder);
		var outside = Path.Combine(Path.GetTempPath(), $"outside-{Guid.NewGuid():N}");
		await File.WriteAllTextAsync(outside, "outside");
		await File.WriteAllLinesAsync(outside + ".meta", ["o.txt", "text/plain"]);
		using var content = new MemoryStream(Bytes("inside"));
		var made = await store.SaveAsync(content, "in.txt", "text/plain", CancellationToken.None);

		foreach (var key in new[]
		{
			$"../{Path.GetFileName(outside)}",
			Path.GetFileName(outside),
			"",
			"..",
			".",
			made.Key + "x",
			made.Key.ToUpperInvariant() + "/",
			$"{made.Key}/../{made.Key}"
		})
			(await store.OpenAsync(key, CancellationToken.None)).Should().BeNull(key);
		await using var opened = (await store.OpenAsync(made.Key, CancellationToken.None))!.Content;

		made.Length.Should().Be(6);
		new StreamReader(opened).ReadToEnd().Should().Be("inside");
	}

	[Test]
	public async Task A_name_with_a_path_in_it_is_kept_as_the_name_only()
	{
		await using var host = await Start();

		var post = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "Path")], ("Photo", "..\\..\\evil/../x.txt", "text/plain", Bytes("x")));
		var show = await host.PageAsync(post.Location!.ToString());

		show.Should().Contain(">x.txt</a></dd>").And.NotContain("evil");
	}

	[Test]
	public async Task A_form_with_a_file_and_no_store_says_what_is_missing()
	{
		await using var host = await PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddHtml();
			},
			app => app.MapModules()
		);

		var post = async () => await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "x")], ("Photo", "a.txt", "text/plain", Bytes("x")));

		(await post.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("WithFiles");
	}

	[Test]
	public async Task Whatever_the_bytes_and_the_name_are_what_comes_back_is_the_same_file()
	{
		var names = Gen.Char["abc 09-_.é日"].List[1, 12].Select(c => string.Concat(c).Trim()).Where(n => n.Length > 0 && !n.StartsWith('.'));

		await Gen.Select(Gen.Byte.Array[0, 2000], names).SampleAsync(
			async t =>
			{
				var (content, name) = t;
				await using var host = await Start();
				var made = await host.PostFilesAsync("/snapshots", "/snapshots/new", [("Title", "p")], ("Photo", name, "application/octet-stream", content));
				if (content.Length == 0)
				{
					// a browser sends an empty part for no file: that is no file
					made.Status.Should().Be(HttpStatusCode.SeeOther);
					(await host.PageAsync(made.Location!.ToString())).Should().NotContain("/files/");
					return;
				}
				var key = System.Text.RegularExpressions.Regex.Match(await host.PageAsync(made.Location!.ToString()), "/files/([0-9a-f]{32})").Groups[1].Value;
				using var download = await host.SendAsync(HttpMethod.Get, $"/files/{key}", accept: "*/*");

				(await download.Content.ReadAsByteArrayAsync()).Should().Equal(content);
				download.Content.Headers.ContentDisposition!.FileNameStar.Should().Be(name);
			},
			iter: 25
		);
	}
}
