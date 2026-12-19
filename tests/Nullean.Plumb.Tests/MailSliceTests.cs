using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using RazorSlices;

namespace Nullean.Plumb.Tests;

/// <summary>A mail written as a Razor slice: HTML, and the text taken from it.</summary>
public sealed class MailSliceTests
{
	private sealed class Confirm(string name, string link) : RazorSlice
	{
		public override Task ExecuteAsync()
		{
			WriteLiteral("<html><head><style>p { color: red }</style><title>x</title></head><body><h1>Confirm</h1><p>Hello ");
			Write(name);
			WriteLiteral(",</p><p>Follow <a href=\"");
			Write(link);
			WriteLiteral("\">this link</a> or <a href=\"");
			Write(link);
			WriteLiteral("\">");
			Write(link);
			WriteLiteral("</a>.</p><ul><li>one</li><li>two</li></ul></body></html>");
			return Task.CompletedTask;
		}
	}

	private sealed class Plain : RazorSlice
	{
		public override Task ExecuteAsync()
		{
			WriteLiteral("Just this.");
			return Task.CompletedTask;
		}
	}

	[Test]
	public async Task A_slice_is_the_HTML_and_the_text_is_taken_from_it()
	{
		var mail = await new Confirm("Ada <b>", "https://example.com/c?a=1&b=2").ComposeAsync("ada@example.com", "Confirm");

		mail.Html.Should().Contain("Hello Ada &lt;b&gt;,").And.Contain("href=\"https://example.com/c?a=1&amp;b=2\"");
		mail.Text.Should().Be("Confirm\n\nHello Ada <b>,\n\nFollow this link (https://example.com/c?a=1&b=2) or https://example.com/c?a=1&b=2.\n\none\ntwo\n");
		mail.Text.Should().NotContain("color: red").And.NotContain("<p>");
		mail.To.Should().Be("ada@example.com");
	}

	[Test]
	public async Task A_slice_of_its_own_is_the_text()
	{
		var mail = await new Confirm("Ada", "https://example.com").ComposeAsync("ada@example.com", "Confirm", new Plain());

		mail.Text.Should().Be("Just this.");
	}

	[Test]
	public async Task A_composed_mail_goes_through_the_outbox_like_any_other()
	{
		await using var host = await Testing.PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder
					.Services
					.AddModules()
					.AddJson()
					.AddMail(o =>
					{
						o.Run = false;
						o.Memory();
					});
			},
			app => app.MapModules()
		);

		host.Service<IMailOutbox>().Send(await new Confirm("Ada", "https://example.com").ComposeAsync("ada@example.com", "Confirm"));
		_ = await host.DeliverMailAsync();

		host.Service<MemoryMailSender>().Sent.Should().ContainSingle().Which.Html.Should().Contain("<h1>Confirm</h1>");
	}

	[Test]
	public async Task A_subject_with_a_line_break_is_still_refused()
	{
		var act = async () => await new Plain().ComposeAsync("ada@example.com", "a\r\nBcc: x@example.com");

		await act.Should().ThrowAsync<ArgumentException>();
	}

	[Test]
	public async Task Whatever_a_name_has_in_it_the_text_says_it_as_written_and_the_HTML_does_not_carry_it_as_markup()
	{
		await Gen.String[Gen.Char["abc<>&\"'é;/=-"], 1, 20].SampleAsync(
			async name =>
			{
				var mail = await new Confirm(name, "https://example.com").ComposeAsync("ada@example.com", "Confirm");

				mail.Text.Should().Contain("Hello " + name + ",");
				mail.Html.Should().Contain("Hello " + System.Text.Encodings.Web.HtmlEncoder.Default.Encode(name) + ",");
				if (name.Any(c => c is '<' or '>' or '&' or '"' or '\''))
					mail.Html.Should().NotContain("Hello " + name + ",");
			},
			iter: 200
		);
	}
}
