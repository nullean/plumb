using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>The words of the default pages in the language of the request.</summary>
public sealed class TextsTests
{
	private static readonly Dictionary<string, string> Dutch = new()
	{
		["Edit"] = "Wijzig",
		["Delete"] = "Verwijder",
		["Delete {0}?"] = "{0} verwijderen?",
		["This cannot be undone."] = "Dit kan niet ongedaan worden.",
		["Cancel"] = "Annuleer",
		["Edit {0}"] = "{0} wijzigen",
		["Save"] = "Bewaar",
		["Title"] = "Titel",
		["Close"] = "Sluit",
		["Actions"] = "Acties",
		["All"] = "Alle"
	};

	private static async Task<WebApplication> Start(Func<string, string?>? other = null)
	{
		var builder = WebApplication.CreateBuilder();
		_ = builder.WebHost.UseTestServer();
		Host.Services(builder);
		_ = builder
			.Services
			.AddModules()
			.AddJson()
			.AddHtml()
			.WithLanguage(c => c.Request.Headers["X-Lang"] == "nl" ? "nl" : "en")
			.WithTexts((c, english) => c.Request.Headers["X-Lang"] == "nl" ? Dutch.GetValueOrDefault(english) : other?.Invoke(english));
		var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapModules();
		await app.StartAsync();
		return app;
	}

	private static async Task<string> Page(WebApplication app, string path, string? language)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		request.Headers.Accept.ParseAdd("text/html");
		if (language is not null)
			request.Headers.Add("X-Lang", language);
		using var response = await app.GetTestClient().SendAsync(request);
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task The_pages_speak_the_language_of_the_request_and_english_otherwise()
	{
		await using var app = await Start();

		var show = await Page(app, "/issues/1", "nl");
		var edit = await Page(app, "/issues/1/edit", "nl");
		var confirm = await Page(app, "/issues/1/delete", "nl");
		var list = await Page(app, "/issues/", "nl");
		var english = await Page(app, "/issues/1", null);

		show
			.Should()
			.Contain(">Wijzig</a>")
			.And
			.Contain("Verwijder")
			.And
			.Contain("<dt>Titel</dt>")
			.And
			.Contain("Dit kan niet ongedaan worden.")
			.And
			.Contain("lang=\"nl\"");
		show.Should().Contain("Sluit").And.Contain(">Alle</a>").And.NotContain(">Edit<").And.NotContain(">Delete<");
		edit.Should().Contain("<h1>issue wijzigen</h1>").And.Contain("Bewaar").And.Contain("Annuleer").And.Contain("Titel");
		confirm.Should().Contain("<h1>Open one verwijderen?</h1>").And.Contain("Annuleer");
		list.Should().Contain("Acties").And.Contain("Wijzig");
		english.Should().Contain(">Edit</a>").And.Contain("<dt>Title</dt>").And.NotContain("Wijzig");
	}

	[Test]
	public async Task A_word_the_translation_has_no_answer_for_stays_english_and_a_blank_one_too()
	{
		await using var app = await Start(english => english == "Edit" ? "" : null);

		var page = await Page(app, "/issues/1", null);

		page.Should().Contain(">Edit</a>").And.Contain("Delete");
	}

	[Test]
	public async Task A_translation_is_encoded_like_any_text()
	{
		await using var app = await Start(english => english == "Edit" ? "<b>&\"" : null);

		var page = await Page(app, "/issues/1", null);

		page.Should().Contain("&lt;b&gt;&amp;").And.NotContain("<b>&");
	}

	[Test]
	public async Task Requests_in_flight_together_never_get_each_others_words()
	{
		await using var app = await Start();

		await Gen
			.Bool
			.List[2, 12]
			.SampleAsync(
				async languages =>
				{
					var pages = await Task.WhenAll(languages.Select(nl => Page(app, "/issues/1/delete", nl ? "nl" : null)));

					for (var i = 0; i < pages.Length; i++)
					{
						pages[i].Contains("Annuleer", StringComparison.Ordinal).Should().Be(languages[i]);
						pages[i].Contains(">Cancel<", StringComparison.Ordinal).Should().Be(!languages[i]);
					}
				},
				iter: 25
			);
	}
}
