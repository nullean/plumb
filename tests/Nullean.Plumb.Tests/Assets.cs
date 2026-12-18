using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.AspNetCore.Html;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Proxy;

namespace Nullean.Plumb.Tests;

public sealed record Asset
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

/// <summary>Where the forwarding tests' other service listens.</summary>
public sealed class Upstream
{
	public string Url { get; set; } = "http://127.0.0.1:1";
}

public sealed class AssetStore
{
	public List<(string File, string Content)> Received { get; } = [];

	public Asset? Find(int id) => id == 1 ? new Asset { Id = 1, Name = "<logo>" } : null;

	public async IAsyncEnumerable<Asset> Watch([EnumeratorCancellation] CancellationToken cancellation)
	{
		yield return new Asset { Id = 1, Name = "<b>" };
		await Task.Yield();
		yield return new Asset { Id = 2, Name = "two" };
	}
}

[GenerateClient]
public sealed class AssetsModule : Module<Asset, int, AssetStore>
{
	protected override void Configure(ModuleBuilder<Asset, int, AssetStore> f)
	{
		f.Show.Use((s, id) => s.Find(id));
		f.Forward("/{id}/mirror/{**rest}", services => services.GetRequiredService<Upstream>().Url + "/items/{id}");
		f.Events.Use((s, cancellation) => s.Watch(cancellation));
		f.Download("content").Use((_, id) => id == 1 ? Download.Stream(new MemoryStream("0123456789"u8.ToArray()), "text/plain", "ten.txt") : null);
		f.Download("blob").Use((_, id) => id == 1 ? Download.Stream(new MemoryStream([0xff, 0x00, 0x01]), "application/octet-stream", "b.bin") : null);
		f.Download("piped").Use(
			(_, _) => Download.Write(async (pipe, cancellation) => _ = await pipe.WriteAsync("piped"u8.ToArray(), cancellation), "text/plain", "p.txt")
		);
		f
			.Upload("raw")
			.MaxBytes(64)
			.UseAsync(async (s, _, upload, cancellation) =>
			{
				while (true)
				{
					var read = await upload.Body.ReadAsync(cancellation);
					if (read.IsCompleted)
					{
						s.Received.Add(("raw", Encoding.UTF8.GetString(read.Buffer)));
						upload.Body.AdvanceTo(read.Buffer.End);
						return true;
					}
					upload.Body.AdvanceTo(read.Buffer.Start, read.Buffer.End);
				}
			});
		f.Upload("typed").UseAsync((s, _, upload, _) =>
		{
			s.Received.Add(("typed", upload.ContentType + "|" + upload.Length));
			return ValueTask.FromResult(true);
		});
		f
			.Upload("files")
			.Form()
			.UseAsync(async (s, _, upload, cancellation) =>
			{
				await foreach (var file in upload.Files(cancellation))
				{
					using var reader = new StreamReader(file.Content);
					s.Received.Add((file.FileName, await reader.ReadToEndAsync(cancellation)));
				}
				return true;
			});
	}
}

public sealed record Feed
{
	public int Id { get; init; }
}

public sealed class FeedsModule : Module<Feed, int, AssetStore>
{
	protected override void Configure(ModuleBuilder<Feed, int, AssetStore> f) =>
		f
			.Events
			.Use((s, cancellation) => Feeds(s, cancellation))
			.Fragment(feed => new HtmlContentBuilder().AppendHtml("<li>").Append($"<{feed.Id}>").AppendHtml("</li>"));

	private static async IAsyncEnumerable<Feed> Feeds(AssetStore store, [EnumeratorCancellation] CancellationToken cancellation)
	{
		await foreach (var asset in store.Watch(cancellation))
			yield return new Feed { Id = asset.Id };
	}
}
