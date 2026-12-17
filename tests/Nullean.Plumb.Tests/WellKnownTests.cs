using System.Net;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Nullean.Plumb.Tests;

/// <summary>The addresses other tools look for: who to tell about a vulnerability, and where a password is changed.</summary>
public sealed class WellKnownTests
{
	private static async Task<(HttpResponseMessage Response, string Body)> Get(Action<WebApplication> map, string path)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		await using var app = builder.Build();
		map(app);
		await app.StartAsync();
		var response = await app.GetTestClient().GetAsync(path);
		return (response, await response.Content.ReadAsStringAsync());
	}

	[Test]
	public async Task Security_txt_says_the_contacts_when_it_expires_and_what_else_was_given()
	{
		var (response, body) = await Get(
			app => app.MapSecurityTxt(o =>
			{
				_ = o.Contact("mailto:security@example.com").Contact("https://example.com/report").Policy("https://example.com/policy");
				o.Expires = new DateTimeOffset(2099, 1, 2, 3, 4, 5, TimeSpan.FromHours(1));
				o.PreferredLanguages = "en, nl";
				o.Canonical = "https://example.com/.well-known/security.txt";
			}),
			"/.well-known/security.txt"
		);

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.ToString().Should().Be("text/plain; charset=utf-8");
		body.Should().Be(
			"Contact: mailto:security@example.com\r\nContact: https://example.com/report\r\nExpires: 2099-01-02T02:04:05Z\r\nPreferred-Languages: en, nl\r\nPolicy: https://example.com/policy\r\nCanonical: https://example.com/.well-known/security.txt\r\n"
		);
	}

	[Test]
	public async Task A_file_that_would_be_invalid_stops_the_app_when_it_is_mapped()
	{
		var noContact = async () => await Get(app => app.MapSecurityTxt(o => o.Expires = DateTimeOffset.UtcNow.AddDays(30)), "/");
		var noExpiry = async () => await Get(app => app.MapSecurityTxt(o => o.Contact("mailto:a@example.com")), "/");
		var expired =
			async () => await Get(
				app => app.MapSecurityTxt(o =>
				{
					_ = o.Contact("mailto:a@example.com");
					o.Expires = DateTimeOffset.UtcNow.AddDays(-1);
				}),
				"/"
			);

		await noContact.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Contact*");
		await noExpiry.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Expires*");
		await expired.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Expires*");
	}

	[Test]
	[Arguments("javascript:alert(1)")]
	[Arguments("ftp://example.com")]
	[Arguments("not a uri")]
	[Arguments("mailto:a@example.com\r\nContact: mailto:evil@example.com")]
	public void A_contact_is_an_https_mailto_or_tel_address_in_one_line(string value)
	{
		var act = () => new SecurityTxtOptions().Contact(value);

		act.Should().Throw<ArgumentException>();
	}

	[Test]
	public async Task Whatever_the_language_and_canonical_say_they_cannot_add_a_line_to_the_file()
	{
		var text = Gen.Char["ab ,\r\n:\t"].List[0, 10].Select(c => string.Concat(c));
		foreach (var value in Enumerable.Range(0, 60).Select(_ => text.Single()))
		{
			var map =
				() => Get(
					app => app.MapSecurityTxt(o =>
					{
						_ = o.Contact("mailto:a@example.com");
						o.Expires = DateTimeOffset.UtcNow.AddDays(30);
						o.PreferredLanguages = value;
					}),
					"/.well-known/security.txt"
				);

			if (value.Any(char.IsControl))
				await map.Should().ThrowAsync<InvalidOperationException>();
			else
				(await map()).Body.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(value.Length == 0 ? 2 : 3);
		}
	}

	[Test]
	public async Task Change_password_goes_to_the_apps_page()
	{
		var (response, _) = await Get(app => app.MapChangePassword("/account/password"), "/.well-known/change-password");

		response.StatusCode.Should().Be(HttpStatusCode.Redirect);
		response.Headers.Location!.OriginalString.Should().Be("/account/password");
	}

	[Test]
	[Arguments("//evil.example/x")]
	[Arguments("https://evil.example/")]
	[Arguments("account")]
	[Arguments("/a\r\nSet-Cookie: x=1")]
	public void The_change_password_page_has_to_be_a_path_of_the_app(string to)
	{
		var builder = WebApplication.CreateBuilder();
		var app = builder.Build();

		var act = () => app.MapChangePassword(to);

		act.Should().Throw<ArgumentException>();
	}
}
