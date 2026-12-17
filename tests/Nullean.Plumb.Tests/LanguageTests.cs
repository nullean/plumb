using System.Text.RegularExpressions;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>The <c>lang</c> of a page says what the app's content is written in.</summary>
public sealed class LanguageTests
{
	private static async Task<string> Lang(Action<PlumbBuilder>? configure, string? acceptLanguage = null)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		Host.Services(builder);
		var modules = builder.Services.AddModules().AddJson().AddHtml();
		configure?.Invoke(modules);
		await using var app = builder.Build();
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules();
		await app.StartAsync();
		using var request = new HttpRequestMessage(HttpMethod.Get, "/widgets/1");
		request.Headers.Accept.ParseAdd("text/html");
		if (acceptLanguage is not null)
			request.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
		using var response = await app.GetTestClient().SendAsync(request);
		return Regex.Match(await response.Content.ReadAsStringAsync(), "<html lang=\"([^\"]*)\"").Groups[1].Value;
	}

	[Test]
	public async Task A_page_is_english_unless_the_app_says_otherwise()
	{
		(await Lang(null)).Should().Be("en");
		(await Lang(b => b.WithLanguage("nl"))).Should().Be("nl");
	}

	[Test]
	public async Task A_language_can_be_chosen_for_each_request_and_nothing_chosen_is_english()
	{
		static string? FromHeader(Microsoft.AspNetCore.Http.HttpContext c) => c.Request.GetTypedHeaders().AcceptLanguage.FirstOrDefault()?.Value.Value;

		(await Lang(b => b.WithLanguage(FromHeader), "de-CH")).Should().Be("de-CH");
		(await Lang(b => b.WithLanguage(FromHeader))).Should().Be("en");
		(await Lang(b => b.WithLanguage(_ => ""))).Should().Be("en");
	}

	[Test]
	public async Task Whatever_the_language_says_it_stays_inside_the_attribute()
	{
		var text = Gen.Char["a-\"'<>& =x"].List[1, 12].Select(c => string.Concat(c));
		foreach (var value in Enumerable.Range(0, 30).Select(_ => text.Single()))
		{
			var lang = await Lang(b => b.WithLanguage(value));

			lang.Should().NotContain("\"").And.NotContain("<").And.NotContain(">");
			System.Net.WebUtility.HtmlDecode(lang).Should().Be(value);
		}
	}
}
