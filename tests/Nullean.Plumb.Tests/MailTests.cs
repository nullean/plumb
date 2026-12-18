using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Testing;

namespace Nullean.Plumb.Tests;

/// <summary>An SMTP server that takes what it is sent and keeps the conversation, to check what goes over the wire.</summary>
internal sealed class FakeSmtp : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly Task _loop;
	private int _failFirst;

	public FakeSmtp(int failFirst = 0)
	{
		_failFirst = failFirst;
		_listener.Start();
		_loop = Task.Run(Accept);
	}

	public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

	public List<string> Messages { get; } = [];

	public int Connections { get; private set; }

	private async Task Accept()
	{
		try
		{
			while (true)
			{
				using var client = await _listener.AcceptTcpClientAsync();
				Connections++;
				try
				{
					await Talk(client);
				}
				catch (IOException)
				{
					// a client that gives up on a refused mail hangs up
				}
			}
		}
		catch (Exception e) when (e is ObjectDisposedException or SocketException or OperationCanceledException or InvalidOperationException) { }
	}

	private async Task Talk(TcpClient client)
	{
		using var stream = client.GetStream();
		using var reader = new StreamReader(stream, Encoding.ASCII);
		await using var writer = new StreamWriter(stream, new ASCIIEncoding()) { NewLine = "\r\n", AutoFlush = true };
		await writer.WriteLineAsync("220 fake");
		while (await reader.ReadLineAsync() is { } line)
		{
			if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
				await writer.WriteLineAsync("250 fake");
			else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
			{
				await writer.WriteLineAsync("354 go");
				var data = new StringBuilder();
				while (await reader.ReadLineAsync() is { } part && part != ".")
					_ = data.AppendLine(part);
				if (_failFirst > 0)
				{
					_failFirst--;
					await writer.WriteLineAsync("451 try later");
				}
				else
				{
					Messages.Add(data.ToString());
					await writer.WriteLineAsync("250 queued");
				}
			}
			else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
			{
				await writer.WriteLineAsync("221 bye");
				return;
			}
			else
				await writer.WriteLineAsync("250 ok");
		}
	}

	public async ValueTask DisposeAsync()
	{
		_listener.Stop();
		await _loop;
	}
}

public sealed class MailTests
{
	private static Task<PlumbHost> Start(Action<MailOptions> mail) =>
		PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddModules().AddJson().AddMail(mail);
			},
			app => app.MapModules()
		);

	[Test]
	public async Task The_fake_smtp_server_can_be_stopped_at_any_moment_without_its_loop_failing()
	{
		// the accept loop may be between two connections when the listener stops: a flake of the other tests when it was not allowed for
		for (var i = 0; i < 300; i++)
		{
			var smtp = new FakeSmtp();
			if (i % 3 == 0)
				await Task.Yield();
			await smtp.DisposeAsync();
		}
	}

	[Test]
	public async Task Mail_is_sent_after_the_request_that_asked_for_it_has_returned()
	{
		await using var host = await Start(o =>
		{
			_ = o.Memory();
			o.Run = false;
		});

		host.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Welcome", "Hello", "<p>Hello</p>"));
		var before = host.Mail.Sent.Count;
		var sent = await host.DeliverMailAsync();

		before.Should().Be(0);
		sent.Should().Be(1);
		var mail = host.Mail.Sent.Single();
		(mail.To, mail.Subject, mail.Text, mail.Html).Should().Be(("ada@example.com", "Welcome", "Hello", "<p>Hello</p>"));
	}

	[Test]
	public async Task The_background_service_sends_without_being_asked()
	{
		await using var host = await Start(o => o.Memory());

		host.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Welcome", "Hello"));
		for (var i = 0; i < 100 && host.Mail.Sent.Count == 0; i++)
			await Task.Delay(20);

		host.Mail.Sent.Should().HaveCount(1);
	}

	[Test]
	public async Task A_mail_that_does_not_go_is_tried_again_then_given_up_on_and_kept_for_looking_at()
	{
		var attempts = 0;
		await using var host = await PlumbHost.StartAsync(
			builder =>
			{
				Host.Services(builder);
				_ = builder.Services.AddSingleton<IMailSender>(new Flaky(() => ++attempts));
				_ = builder
					.Services
					.AddModules()
					.AddJson()
					.AddMail(o =>
					{
						o.Run = false;
						o.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero];
					});
			},
			app => app.MapModules()
		);

		host.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Never", "x"));
		var sent = await host.DeliverMailAsync();

		sent.Should().Be(0);
		attempts.Should().Be(3);
		host.Service<IMailOutbox>().Failed.Should().ContainSingle().Which.Error.Should().Be("no route");
	}

	private sealed class Flaky(Func<int> count) : IMailSender
	{
		public ValueTask SendAsync(Mail mail, CancellationToken cancellation)
		{
			_ = count();
			throw new InvalidOperationException("no route");
		}
	}

	[Test]
	public async Task A_mail_that_goes_on_the_second_try_is_sent_once()
	{
		await using var smtp = new FakeSmtp(failFirst: 1);
		await using var host = await Start(o =>
		{
			o.From = "app@example.com";
			_ = o.Smtp("127.0.0.1", smtp.Port, ssl: false);
			o.Run = false;
			o.RetryDelays = [TimeSpan.Zero];
		});

		host.Service<IMailOutbox>().Send(new Mail("ada@example.com", "Hello there", "Plain text", "<b>Bold</b>"));
		var sent = await host.DeliverMailAsync();

		sent.Should().Be(1);
		smtp.Messages.Should().ContainSingle();
		var wire = smtp.Messages[0];
		wire.Should().Contain("Subject: Hello there").And.Contain("To: ada@example.com").And.Contain("From: app@example.com");
		wire.Should().Contain("text/plain").And.Contain("text/html").And.Contain("Plain text").And.Contain("<b>Bold</b>");
	}

	[Test]
	public async Task Smtp_without_a_from_address_and_no_transport_at_all_stop_the_app_from_starting()
	{
		var noFrom = async () => await Start(o => o.Smtp("127.0.0.1", 25));
		var nothing =
			async () => await Start(_ =>
			{ });

		(await noFrom.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("From");
		(await nothing.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("somewhere to send to");
	}

	[Test]
	[Arguments("not an address")]
	[Arguments("ada@example.com\r\nBcc: spy@example.com")]
	[Arguments("Ada <ada@example.com>")]
	[Arguments("")]
	public void An_address_that_is_not_one_plain_address_is_refused(string to)
	{
		var make = () => new Mail(to, "Hi", "x");

		make.Should().Throw<ArgumentException>();
	}

	[Test]
	public void Any_subject_with_a_line_break_is_refused_and_any_without_is_one_header()
	{
		var plain = Gen.Char["abc XYZ09.,:!é日"].List[0, 40].Select(c => string.Concat(c));
		var broken = Gen.Select(plain, Gen.OneOf("\r", "\n", "\r\n"), plain).Select((a, b, c) => a + b + c);

		broken.Sample(subject => new Action(() => _ = new Mail("ada@example.com", subject, "x")).Should().Throw<ArgumentException>());
		plain.Sample(subject => new Mail("ada@example.com", subject, "x").Subject.Should().Be(subject));
	}
}
