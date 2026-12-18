using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>Mail that is kept as files until it has gone, so a stop between asking and sending loses nothing.</summary>
public sealed class SpoolTests
{
	private static string NewFolder() => Path.Combine(Path.GetTempPath(), $"spool-{Guid.NewGuid():N}");

	private static Task<PlumbHost> Start(string folder, Action<MailOptions>? configure = null, IMailSender? sender = null) =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				if (sender is not null)
					_ = builder.Services.AddSingleton(sender);
				_ = builder
					.Services
					.AddModules()
					.AddJson()
					.AddMail(o =>
					{
						if (sender is null)
							_ = o.Memory();
						_ = o.Spool(folder);
						o.Run = false;
						o.RetryDelays = [TimeSpan.Zero];
						configure?.Invoke(o);
					});
			},
			app => app.MapModules()
		);

	private static string[] Pending(string folder) => Directory.GetFiles(folder, "*.json");

	private sealed class Refusing : IMailSender
	{
		public ValueTask SendAsync(Mail mail, CancellationToken cancellation) => throw new InvalidOperationException("no route");
	}

	[Test]
	public async Task Mail_that_was_asked_for_and_not_sent_before_a_stop_is_sent_when_the_app_starts_again()
	{
		var folder = NewFolder();
		await using (var first = await Start(folder))
		{
			first.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Welcome", "Hello", "<p>Hello</p>") { From = "other@example.com" });
			first.Service<IMailOutbox>().Send(new Mail("bob@example.com", "Second", "Two"));
			Pending(folder).Should().HaveCount(2);
		}

		await using var second = await Start(folder);
		var sent = await second.DeliverMailAsync();

		sent.Should().Be(2);
		second.Mail.Sent.Select(m => m.Subject).Should().Equal("Welcome", "Second");
		second.Mail.Sent[0].Should().BeEquivalentTo(new Mail("ada@example.com", "Welcome", "Hello", "<p>Hello</p>") { From = "other@example.com" });
		Pending(folder).Should().BeEmpty();
	}

	[Test]
	public async Task A_mail_that_has_gone_is_not_sent_again_at_the_next_start()
	{
		var folder = NewFolder();
		await using (var first = await Start(folder))
		{
			first.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Once", "x"));
			_ = await first.DeliverMailAsync();
		}

		await using var second = await Start(folder);
		var sent = await second.DeliverMailAsync();

		sent.Should().Be(0);
		Pending(folder).Should().BeEmpty();
	}

	[Test]
	public async Task A_mail_given_up_on_is_moved_aside_and_not_tried_at_every_start()
	{
		var folder = NewFolder();
		await using (var first = await Start(folder, sender: new Refusing()))
		{
			first.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Never", "x"));
			_ = await first.DeliverMailAsync();
			first.Service<IMailOutbox>().Failed.Should().ContainSingle();
		}

		await using var second = await Start(folder);
		var sent = await second.DeliverMailAsync();

		sent.Should().Be(0);
		Pending(folder).Should().BeEmpty();
		Directory.GetFiles(Path.Combine(folder, "failed")).Should().ContainSingle();
	}

	[Test]
	public async Task A_file_that_cannot_be_read_is_set_aside_and_the_rest_still_goes()
	{
		var folder = NewFolder();
		await using (var first = await Start(folder))
			first.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Good", "x"));
		await File.WriteAllTextAsync(Path.Combine(folder, "00000000000000000001-broken.json"), "{ not json");
		await File.WriteAllTextAsync(Path.Combine(folder, "00000000000000000002-empty.json"), "{}");

		await using var second = await Start(folder);
		var sent = await second.DeliverMailAsync();

		sent.Should().Be(1);
		second.Mail.Sent.Single().Subject.Should().Be("Good");
		Directory.GetFiles(Path.Combine(folder, "failed")).Should().HaveCount(2).And.OnlyContain(f => f.EndsWith(".unreadable", StringComparison.Ordinal));
	}

	[Test]
	public async Task Without_a_spool_nothing_is_written()
	{
		var folder = NewFolder();
		await using var host = await PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder
					.Services
					.AddModules()
					.AddJson()
					.AddMail(o =>
					{
						_ = o.Memory();
						o.Run = false;
					});
			},
			app => app.MapModules()
		);

		host.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Hi", "x"));

		Directory.Exists(folder).Should().BeFalse();
		(await host.DeliverMailAsync()).Should().Be(1);
	}

	[Test]
	public async Task Whatever_a_mail_says_it_comes_back_from_the_file_as_it_went_in()
	{
		var texts = Gen.String.Select(s => s.Replace('\r', ' ').Replace('\n', ' ')).Select(s => s.Length > 200 ? s[..200] : s);
		var bodies = Gen.OneOf(Gen.String, Gen.Const("quote \" backslash \\ <b>é日\u2028</b> \n line"), Gen.Const(""));

		await Gen.Select(texts, bodies, Gen.Bool).SampleAsync(
			async t =>
			{
				var (subject, text, withHtml) = t;
				var folder = NewFolder();
				var mail = new Mail("ada@example.com", subject, text, withHtml ? text + "<p>" : null) { From = withHtml ? "f@example.com" : null };
				await using (var first = await Start(folder))
					first.Service<IMailOutbox>().Send(mail);

				await using var second = await Start(folder);
				_ = await second.DeliverMailAsync();

				second.Mail.Sent.Should().ContainSingle().Which.Should().BeEquivalentTo(mail);
			},
			iter: 40
		);
	}

	[Test]
	public async Task A_spool_that_cannot_be_made_stops_the_app_rather_than_dropping_mail()
	{
		var file = Path.Combine(Path.GetTempPath(), $"spool-file-{Guid.NewGuid():N}");
		await File.WriteAllTextAsync(file, "in the way");

		var start = async () => await Start(file);

		await start.Should().ThrowAsync<Exception>();
	}
}
