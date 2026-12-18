using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nullean.Plumb;

/// <summary>An email: who it is to, what it says as text and, when there is one, as HTML.</summary>
public sealed record Mail
{
	/// <param name="to">One address.</param>
	/// <param name="subject">One line: a line break in it is refused, because that is how a header is made to say more than it was meant to.</param>
	/// <param name="text">The body as text, which every client can show.</param>
	/// <param name="html">The same as HTML, or null.</param>
	public Mail(string to, string subject, string text, string? html = null)
	{
		if (!MailAddress.TryCreate(to, out var address) || address.Address != to.Trim())
			throw new ArgumentException($"'{to}' is not an email address.", nameof(to));
		if (subject.AsSpan().ContainsAny('\r', '\n') || subject.Length > 998)
			throw new ArgumentException("A subject is one line.", nameof(subject));
		(To, Subject, Text, Html) = (address.Address, subject, text, html);
	}

	public string To { get; }

	public string Subject { get; }

	public string Text { get; }

	public string? Html { get; }

	/// <summary>Whom it is from, when not the app's own address.</summary>
	public string? From { get; init; }
}

/// <summary>Where mail goes when it leaves the app. Plumb ships SMTP and a memory one for tests; anything else (an API, a queue) implements this.</summary>
public interface IMailSender
{
	/// <summary>Sends one mail. Throw when it did not go: it is tried again, then given up on and logged.</summary>
	ValueTask SendAsync(Mail mail, CancellationToken cancellation);
}

/// <summary>Mail the app has asked to send. Asking returns at once: a request never waits for a mail server.</summary>
public interface IMailOutbox
{
	/// <summary>
	/// Queues the mail. It is sent by a background service, with retries. What is queued when the app stops is lost, unless the outbox keeps a spool
	/// (<see cref="MailOptions.Spool"/>), which holds it until it has gone.
	/// </summary>
	void Send(Mail mail);

	/// <summary>Sends what is queued now, with the retries, and returns how many went. The background service does this by itself; a test, or a stop, calls it.</summary>
	Task<int> DeliverAsync(CancellationToken cancellation = default);

	/// <summary>The mail that was given up on after its last try, newest last: for a page, a log, a metric.</summary>
	IReadOnlyList<(Mail Mail, string Error)> Failed { get; }
}

/// <summary>Keeps what it is given, for a test to read. It sends nothing.</summary>
public sealed class MemoryMailSender : IMailSender
{
	private readonly ConcurrentQueue<Mail> _sent = new();

	/// <summary>What was sent, in order.</summary>
	public IReadOnlyList<Mail> Sent => [.. _sent];

	public ValueTask SendAsync(Mail mail, CancellationToken cancellation)
	{
		_sent.Enqueue(mail);
		return default;
	}
}

public sealed class MailOptions
{
	internal bool UseMemorySender;
	internal SmtpSettings? SmtpSettings;
	internal string? SpoolDirectory;

	/// <summary>The address mail is from unless it says otherwise. Required with SMTP.</summary>
	public string? From { get; set; }

	/// <summary>How long to wait before each new try of a mail that did not go; the mail is given up on after the last. Three tries by default.</summary>
	public IReadOnlyList<TimeSpan> RetryDelays { get; set; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

	/// <summary>False for a test: nothing is sent until <c>DeliverAsync</c> is called on the outbox, so a test says when.</summary>
	public bool Run { get; set; } = true;

	/// <summary>Sends over SMTP with STARTTLS, with the account's own credentials when given. Needs <see cref="From"/>.</summary>
	public MailOptions Smtp(string host, int port = 587, string? user = null, string? password = null, bool ssl = true)
	{
		SmtpSettings = new SmtpSettings(host, port, user, password, ssl);
		return this;
	}

	/// <summary>
	/// Keeps each mail as a file in <paramref name="directory"/> from the moment it is asked for until it has gone, so a restart, a crash or a deploy does not lose what
	/// was queued: what is left is sent when the app starts. Mail given up on after its last try is moved to <c>failed/</c> there, for a person to look at.
	/// A mail is sent at least once: one that went just before a crash is sent again. Mail is personal data, so the directory is the app's own and not shared;
	/// asking to send fails (and so does the request) when the file cannot be written, rather than losing the mail quietly. The directory is for one instance.
	/// </summary>
	public MailOptions Spool(string directory)
	{
		SpoolDirectory = directory;
		return this;
	}

	/// <summary>Keeps mail in memory (<see cref="MemoryMailSender"/>) instead of sending it: for development and tests.</summary>
	public MailOptions Memory()
	{
		UseMemorySender = true;
		return this;
	}
}

internal sealed record SmtpSettings(string Host, int Port, string? User, string? Password, bool Ssl);

internal sealed class SmtpMailSender(SmtpSettings settings, string from) : IMailSender
{
	public async ValueTask SendAsync(Mail mail, CancellationToken cancellation)
	{
		using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.Ssl, DeliveryMethod = SmtpDeliveryMethod.Network };
		if (settings.User is not null)
			client.Credentials = new NetworkCredential(settings.User, settings.Password);
		using var message = new MailMessage(mail.From ?? from, mail.To) { Subject = mail.Subject };
		if (mail.Html is { } html)
		{
			message.Body = mail.Text;
			message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(mail.Text, null, "text/plain"));
			message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, null, "text/html"));
		}
		else
			message.Body = mail.Text;
		await client.SendMailAsync(message, cancellation).ConfigureAwait(false);
	}
}

internal sealed class MailOutbox : IMailOutbox
{
	private readonly Channel<(Mail Mail, string? File)> _queue = Channel.CreateUnbounded<(Mail, string?)>();
	private readonly ConcurrentQueue<(Mail, string)> _failed = new();
	private readonly IMailSender _sender;
	private readonly MailOptions _options;
	private readonly TimeProvider _time;
	private readonly ILogger<MailOutbox> _logger;
	private readonly string? _spool;

	public MailOutbox(IMailSender sender, MailOptions options, TimeProvider time, ILogger<MailOutbox> logger)
	{
		(_sender, _options, _time, _logger) = (sender, options, time, logger);
		if (options.SpoolDirectory is not { Length: > 0 } directory)
			return;
		_spool = Path.GetFullPath(directory);
		_ = Directory.CreateDirectory(_spool);
		_ = Directory.CreateDirectory(Path.Combine(_spool, "failed"));
		// what a stop or a crash left, in the order it was asked for
		foreach (var file in Directory.EnumerateFiles(_spool, "*.json").Order(StringComparer.Ordinal))
		{
			if (SpoolFile.Read(file) is { } mail)
				_ = _queue.Writer.TryWrite((mail, file));
			else
			{
				_logger.LogError("The spooled mail {File} could not be read and is moved to failed/.", Path.GetFileName(file));
				Move(file, ".unreadable");
			}
		}
	}

	public IReadOnlyList<(Mail Mail, string Error)> Failed => [.. _failed];

	public void Send(Mail mail)
	{
		var file = _spool is null ? null : SpoolFile.Write(_spool, mail, _time.GetUtcNow());
		_ = _queue.Writer.TryWrite((mail, file));
	}

	public async Task<int> DeliverAsync(CancellationToken cancellation = default)
	{
		var sent = 0;
		while (_queue.Reader.TryRead(out var item))
			sent += await Deliver(item.Mail, item.File, cancellation).ConfigureAwait(false);
		return sent;
	}

	public async Task Run(CancellationToken stopping)
	{
		await foreach (var (mail, file) in _queue.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
			_ = await Deliver(mail, file, stopping).ConfigureAwait(false);
	}

	private async Task<int> Deliver(Mail mail, string? file, CancellationToken cancellation)
	{
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				await _sender.SendAsync(mail, cancellation).ConfigureAwait(false);
				if (file is not null)
					File.Delete(file);
				return 1;
			}
			catch (Exception e) when (e is not OperationCanceledException)
			{
				if (attempt >= _options.RetryDelays.Count)
				{
					// the address is a person's: it is not written to a log
					_logger.LogError(e, "A mail with the subject '{Subject}' was given up on after {Attempts} tries.", mail.Subject, attempt + 1);
					_failed.Enqueue((mail, e.Message));
					if (file is not null)
						Move(file, "");
					return 0;
				}
				await Task.Delay(_options.RetryDelays[attempt], _time, cancellation).ConfigureAwait(false);
			}
		}
	}

	private void Move(string file, string suffix) => File.Move(file, Path.Combine(_spool!, "failed", Path.GetFileName(file) + suffix), true);
}

/// <summary>A mail as a file: written whole to a name nothing reads, then renamed, so a crash leaves either no file or a complete one.</summary>
internal static class SpoolFile
{
	public static string Write(string directory, Mail mail, DateTimeOffset now)
	{
		var name = $"{now.UtcTicks:D20}-{Guid.NewGuid():N}";
		var temporary = Path.Combine(directory, name + ".tmp");
		using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteString("to", mail.To);
			writer.WriteString("subject", mail.Subject);
			writer.WriteString("text", mail.Text);
			if (mail.Html is not null)
				writer.WriteString("html", mail.Html);
			if (mail.From is not null)
				writer.WriteString("from", mail.From);
			writer.WriteEndObject();
			writer.Flush();
			stream.Flush(true);
		}
		var file = Path.Combine(directory, name + ".json");
		File.Move(temporary, file);
		return file;
	}

	public static Mail? Read(string file)
	{
		try
		{
			using var document = JsonDocument.Parse(File.ReadAllBytes(file));
			var root = document.RootElement;

			string? Get(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

			return new Mail(Get("to")!, Get("subject")!, Get("text")!, Get("html")) { From = Get("from") };
		}
		catch (Exception e) when (e is JsonException or ArgumentException or IOException)
		{
			return null;
		}
	}
}

internal sealed class MailWorker(MailOutbox outbox, MailOptions options) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) => options.Run ? outbox.Run(stoppingToken) : Task.CompletedTask;
}

public static class MailRegistration
{
	/// <summary>
	/// Lets the app send mail: <c>mail.Send(new Mail("ada@example.com", "Welcome", "Hello"))</c> on <see cref="IMailOutbox"/> returns at once, and a
	/// background service sends it, trying again when the server does not take it. It needs somewhere to send to: <c>o.Smtp(...)</c> (with <c>o.From</c>),
	/// <c>o.Memory()</c> for development and tests, or your own <see cref="IMailSender"/> in the services; the app does not start without one, so
	/// mail is never silently dropped.
	/// </summary>
	public static PlumbBuilder AddMail(this PlumbBuilder builder, Action<MailOptions>? configure = null)
	{
		var options = new MailOptions();
		configure?.Invoke(options);
		_ = builder.Services.AddSingleton(options);
		if (options.UseMemorySender)
			builder.Services.TryAddSingleton<MemoryMailSender>();
		builder.Services.TryAddSingleton<IMailSender>(
			provider =>
				options switch
				{
					{ UseMemorySender: true } => provider.GetRequiredService<MemoryMailSender>(),
					{ SmtpSettings: { } smtp } when options.From is { Length: > 0 } from => new SmtpMailSender(smtp, from),
					{ SmtpSettings: not null } =>
						throw new InvalidOperationException("AddMail with Smtp needs MailOptions.From: the address the mail is from."),
					_ => throw new InvalidOperationException("AddMail needs somewhere to send to: o.Smtp(...), o.Memory() or an IMailSender in the services.")
				}
		);
		_ = builder.Services.AddSingleton<MailOutbox>();
		_ = builder.Services.AddSingleton<IMailOutbox>(provider => provider.GetRequiredService<MailOutbox>());
		_ = builder.Services.AddHostedService<MailWorker>();
		return builder;
	}
}
