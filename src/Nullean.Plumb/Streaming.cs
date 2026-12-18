using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Nullean.Plumb;

/// <summary><c>GET /{route}/events</c> as server-sent events: one event per item, for as long as the call yields them.</summary>
public sealed class EventsOperation<T, TService> : Operation where T : class where TService : class
{
	internal Func<TService, RequestContext, IAsyncEnumerable<T>>? Call;
	internal Func<T, IHtmlContent>? Html;
	internal Func<T, string?>? EventId;
	internal string? EventName;
	internal TimeSpan? RetryAfter;
	internal TimeSpan? HeartbeatEvery = TimeSpan.FromSeconds(15);
	internal override bool HasCall => Call is not null;

	/// <summary>
	/// The <c>id:</c> of each event. A browser sends the last one it saw as <c>Last-Event-ID</c> when it reconnects, which a call reads from
	/// <see cref="RequestContext.LastEventId"/> to carry on from there instead of losing what came in between.
	/// </summary>
	public EventsOperation<T, TService> Id(Func<T, string?> id)
	{
		EventId = id;
		return this;
	}

	/// <summary>The <c>event:</c> name of every event, which a client listens to by name (<c>addEventListener("note", ...)</c>).</summary>
	public EventsOperation<T, TService> Name(string name)
	{
		EventName = name;
		return this;
	}

	/// <summary>The <c>retry:</c> a browser waits before it reconnects, sent once at the start. Without it the browser decides (about 3 seconds).</summary>
	public EventsOperation<T, TService> Retry(TimeSpan after)
	{
		RetryAfter = after;
		return this;
	}

	/// <summary>
	/// How long a quiet stream goes before a comment line is sent to keep it open through proxies that cut an idle connection (nginx
	/// does after 60 seconds). Every 15 seconds unless said otherwise; <c>null</c> sends none.
	/// </summary>
	public EventsOperation<T, TService> Heartbeat(TimeSpan? every)
	{
		HeartbeatEvery = every;
		return this;
	}

	/// <summary>Each event's data is the item as JSON.</summary>
	public EventsOperation<T, TService> Use(Func<TService, CancellationToken, IAsyncEnumerable<T>> call)
	{
		Call = (s, request) => call(s, request.Cancellation);
		return this;
	}

	public EventsOperation<T, TService> Use(Func<TService, RequestContext, CancellationToken, IAsyncEnumerable<T>> call)
	{
		Call = (s, request) => call(s, request, request.Cancellation);
		return this;
	}

	/// <summary>
	/// The stream is what this module changes: each item that is created, updated, patched or returned by an action, as it happens, with no
	/// code in the service. A deleted item has none to send. With tenants (<c>WithTenants</c>) a request sees the changes of its own tenant only. Changes of this process only; see <see cref="IChangeFeed{T}"/>.
	/// </summary>
	public EventsOperation<T, TService> Changes()
	{
		Call = static (_, request) => Items(request.Services!.GetRequiredService<ChangeFeeds>().For<T>().Watch(request.Cancellation), request.Tenant);
		return this;
	}

	// a tenant's stream has its own changes and nobody else's: for an app without tenants both are null
	private static async IAsyncEnumerable<T> Items(IAsyncEnumerable<Change<T>> changes, string? tenant)
	{
		await foreach (var change in changes.ConfigureAwait(false))
		{
			if (change.Item is { } item && string.Equals(change.Tenant, tenant, StringComparison.Ordinal))
				yield return item;
		}
	}

	/// <summary>Sends HTML instead, which is what htmx swaps into a page. Build it with an <see cref="HtmlContentBuilder"/> so values are encoded.</summary>
	public EventsOperation<T, TService> Fragment(Func<T, IHtmlContent> html)
	{
		Html = html;
		return this;
	}
}

/// <summary>Something to send a client that is not a representation of the item: a file.</summary>
public sealed class Download
{
	private Download(Stream? stream, Func<PipeWriter, CancellationToken, Task>? write, string contentType, string? fileName) =>
		(Content, Writer, ContentType, FileName) = (stream, write, contentType, fileName);

	internal Stream? Content { get; }
	internal Func<PipeWriter, CancellationToken, Task>? Writer { get; }

	public string ContentType { get; }

	/// <summary>Offers it as a file of this name; without one a browser shows what it can.</summary>
	public string? FileName { get; }

	/// <summary>A stream, disposed once sent. A seekable one answers range requests.</summary>
	public static Download Stream(Stream content, string contentType, string? fileName = null) => new(content, null, contentType, fileName);

	/// <summary>Writes straight into the response's pipe, with nothing buffered in between.</summary>
	public static Download Write(Func<PipeWriter, CancellationToken, Task> write, string contentType, string? fileName = null) =>
		new(null, write, contentType, fileName);
}

/// <summary>One file of a multipart upload. Read <see cref="Content"/> before asking for the next.</summary>
public sealed record UploadFile(string Name, string FileName, string ContentType, Stream Content);

/// <summary>A request body to be read as it arrives.</summary>
public sealed class Upload
{
	private readonly HttpRequest _request;
	private readonly MultipartReader? _multipart;
	private MultipartSection? _next;

	internal Upload(HttpRequest request, MultipartReader? multipart, MultipartSection? next) => (_request, _multipart, _next) = (request, multipart, next);

	public string? ContentType => _request.ContentType;

	public long? Length => _request.ContentLength;

	/// <summary>The body as it is, for a client that sends one file and nothing else.</summary>
	public PipeReader Body => _multipart is null ? _request.BodyReader : throw new InvalidOperationException("This is a multipart upload: read its Files().");

	/// <summary>The files of a multipart upload, one at a time, none of them buffered.</summary>
	public async IAsyncEnumerable<UploadFile> Files([EnumeratorCancellation] CancellationToken cancellation = default)
	{
		if (_multipart is null)
			throw new BadHttpRequestException("A multipart/form-data body was expected.", StatusCodes.Status415UnsupportedMediaType);
		for (var section = _next; section is not null; section = await _multipart.ReadNextSectionAsync(cancellation).ConfigureAwait(false))
		{
			_next = null;
			if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) && disposition.FileName.HasValue)
			{
				yield return new UploadFile(
					HeaderUtilities.RemoveQuotes(disposition.Name).ToString(),
					HeaderUtilities.RemoveQuotes(disposition.FileName).ToString(),
					section.ContentType ?? "application/octet-stream",
					section.Body
				);
			}
		}
	}
}

/// <summary>An action on an item that reads the body as it arrives: <c>POST /{route}/{id}/{name}</c>.</summary>
public sealed class UploadAction<T, TId, TService>(string name) : ActionOperation<TId, TService>(name) where T : class where TService : class
{
	internal Func<TService, TId, Upload, RequestContext, ValueTask<object?>>? Call;
	internal long Limit = 30_000_000;
	internal bool OffersForm;

	/// <summary>
	/// The item's page offers a form with a file input that posts here as <c>multipart/form-data</c>, with its antiforgery token as the first field.
	/// Say it for an upload that reads <see cref="Upload.Files"/>; one that reads <see cref="Upload.Body"/> is for a client that sends the file alone.
	/// </summary>
	public UploadAction<T, TId, TService> Form()
	{
		OffersForm = true;
		return this;
	}

	/// <summary>The most a body may hold; 30 MB unless said otherwise. More is a 413.</summary>
	public UploadAction<T, TId, TService> MaxBytes(long limit)
	{
		Limit = limit;
		return this;
	}

	/// <inheritdoc cref="UpdateOperation{T,TId,TService}.When(Func{T,bool})"/>
	public UploadAction<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public UploadAction<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <inheritdoc cref="ShowOperation{T,TId,TService}.Authorize(string)"/>
	public UploadAction<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	public UploadAction<T, TId, TService> UseAsync<TResult>(Func<TService, TId, Upload, CancellationToken, ValueTask<TResult>> call)
	{
		Returns = typeof(TResult);
		Call = async (s, id, upload, request) => await call(s, id, upload, request.Cancellation).ConfigureAwait(false);
		return this;
	}

	public UploadAction<T, TId, TService> UseAsync<TResult>(Func<TService, TId, Upload, RequestContext, CancellationToken, ValueTask<TResult>> call)
	{
		Returns = typeof(TResult);
		Call = async (s, id, upload, request) => await call(s, id, upload, request, request.Cancellation).ConfigureAwait(false);
		return this;
	}
}

/// <summary>A file belonging to an item: <c>GET /{route}/{id}/{name}</c>.</summary>
public sealed class DownloadOperation<T, TId, TService>(string name) : Operation where T : class where TService : class
{
	internal Func<TService, TId, RequestContext, ValueTask<Download?>>? Call;
	internal override bool HasCall => Call is not null;

	public string Name { get; } = name;

	/// <inheritdoc cref="UpdateOperation{T,TId,TService}.When(Func{T,bool})"/>
	public DownloadOperation<T, TId, TService> When(Func<T, bool> allows) => When((item, _) => allows(item));

	public DownloadOperation<T, TId, TService> When(Func<T, RequestContext, bool> allows)
	{
		Condition = (item, request) => allows((T)item, request);
		return this;
	}

	/// <inheritdoc cref="ShowOperation{T,TId,TService}.Authorize(string)"/>
	public DownloadOperation<T, TId, TService> Authorize(string policy)
	{
		Policy = policy;
		return this;
	}

	/// <summary>
	/// The <c>Cache-Control</c> of a success of this operation, and of nothing else: an error answers none. Plumb never sets one itself, and does
	/// not know whether the answer is for one user: when it is, say <c>private</c> and add a <c>Vary</c> for what tells users apart (<c>Cookie</c>, <c>Authorization</c>).
	/// </summary>
	public DownloadOperation<T, TId, TService> CacheControl(string directives)
	{
		CacheControlValue = Directives(directives);
		return this;
	}

	/// <summary>Null is a 404.</summary>
	public DownloadOperation<T, TId, TService> Use(Func<TService, TId, Download?> call)
	{
		Call = (s, id, _) => new(call(s, id));
		return this;
	}

	public DownloadOperation<T, TId, TService> Use(Func<TService, TId, RequestContext, Download?> call)
	{
		Call = (s, id, request) => new(call(s, id, request));
		return this;
	}

	public DownloadOperation<T, TId, TService> UseAsync(Func<TService, TId, CancellationToken, ValueTask<Download?>> call)
	{
		Call = (s, id, request) => call(s, id, request.Cancellation);
		return this;
	}

	public DownloadOperation<T, TId, TService> UseAsync(Func<TService, TId, RequestContext, CancellationToken, ValueTask<Download?>> call)
	{
		Call = (s, id, request) => call(s, id, request, request.Cancellation);
		return this;
	}
}

internal static class Streams
{
	/// <summary>Writes the stream as <c>text/event-stream</c>: an event per item, a comment while it is quiet, until the client leaves.</summary>
	public static async Task Events<T>(
		HttpContext context,
		IAsyncEnumerable<T> items,
		Func<T, string> data,
		Func<T, string?>? id,
		string? name,
		TimeSpan? retry,
		TimeSpan? heartbeat
	)
	{
		var cancellation = context.RequestAborted;
		var response = context.Response;
		response.ContentType = "text/event-stream";
		response.Headers.CacheControl = "no-cache";
		// nginx buffers a response unless told not to, which holds every event back
		response.Headers["X-Accel-Buffering"] = "no";
		var body = response.BodyWriter;
		if (retry is { } after)
			Write(body, $"retry: {(long)after.TotalMilliseconds}\n\n");
		await body.FlushAsync(cancellation).ConfigureAwait(false);
		await using var enumerator = items.GetAsyncEnumerator(cancellation);
		var next = enumerator.MoveNextAsync().AsTask();
		try
		{
			while (true)
			{
				if (heartbeat is { } every && !next.IsCompleted)
				{
					using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
					var tick = Task.Delay(every, wait.Token);
					if (await Task.WhenAny(next, tick).ConfigureAwait(false) == tick)
					{
						Write(body, ": keep-alive\n\n");
						await body.FlushAsync(cancellation).ConfigureAwait(false);
						continue;
					}
					await wait.CancelAsync().ConfigureAwait(false);
				}
				if (!await next.ConfigureAwait(false))
					break;
				var item = enumerator.Current;
				Write(body, Frame(item, data, id, name));
				await body.FlushAsync(cancellation).ConfigureAwait(false);
				next = enumerator.MoveNextAsync().AsTask();
			}
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			// the client left
		}
	}

	private static string Frame<T>(T item, Func<T, string> data, Func<T, string?>? id, string? name)
	{
		var frame = new StringBuilder();
		// a value with a line break would end the field and start another
		if (id?.Invoke(item) is { Length: > 0 } eventId)
			_ = frame.Append("id: ").Append(eventId.ReplaceLineEndings(" ")).Append('\n');
		if (name is { Length: > 0 })
			_ = frame.Append("event: ").Append(name.ReplaceLineEndings(" ")).Append('\n');
		foreach (var line in data(item).ReplaceLineEndings("\n").Split('\n'))
			_ = frame.Append("data: ").Append(line).Append('\n');
		return frame.Append('\n').ToString();
	}

	private static void Write(PipeWriter writer, string text) => writer.Write(Encoding.UTF8.GetBytes(text));

	public static string Render(IHtmlContent content)
	{
		using var writer = new StringWriter();
		content.WriteTo(writer, HtmlEncoder.Default);
		return writer.ToString();
	}

	public static async Task Send(HttpContext context, Download download)
	{
		if (download.Content is { } stream)
		{
			await Results.Stream(stream, download.ContentType, download.FileName, enableRangeProcessing: true).ExecuteAsync(context).ConfigureAwait(false);
			return;
		}
		context.Response.ContentType = download.ContentType;
		if (download.FileName is { } name)
		{
			var disposition = new ContentDispositionHeaderValue("attachment");
			disposition.SetHttpFileName(name);
			context.Response.Headers.ContentDisposition = disposition.ToString();
		}
		await download.Writer!(context.Response.BodyWriter, context.RequestAborted).ConfigureAwait(false);
		_ = await context.Response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
	}

	// the server's own limit where it has one; where it does not (a test server), a count as the body is read
	public static void Limit(HttpContext context, long limit)
	{
		if (context.Request.ContentLength > limit)
			throw TooLarge();
		if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
			feature.MaxRequestBodySize = limit;
		else
			context.Request.Body = new LimitedStream(context.Request.Body, limit);
	}

	private static BadHttpRequestException TooLarge() => new("The body is too large.", StatusCodes.Status413PayloadTooLarge);

	private sealed class LimitedStream(Stream inner, long limit) : Stream
	{
		private long _read;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => _read; set => throw new NotSupportedException(); }

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			Counted(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
			ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

		public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

		private int Counted(int read)
		{
			_read += read;
			return _read > limit ? throw TooLarge() : read;
		}

		public override void Flush()
		{ }

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
