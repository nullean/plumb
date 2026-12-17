using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Tests;

public sealed record Tick
{
	public int Id { get; init; }
}

public sealed record Hush
{
	public int Id { get; init; }
}

public sealed record Phrase
{
	public int Id { get; init; }

	public string Text { get; init; } = "";
}

public sealed class TickerStore
{
	/// <summary>What the <c>/phrases/events</c> stream says, as a test sets it.</summary>
	public string Says { get; set; } = "";

	/// <summary>Three ticks after <paramref name="after"/>, with a pause that is longer than a heartbeat.</summary>
	public async IAsyncEnumerable<int> Ticks(int after, TimeSpan pause, [EnumeratorCancellation] CancellationToken cancellation)
	{
		for (var i = 1; i <= 3; i++)
		{
			await Task.Delay(pause, cancellation);
			yield return after + i;
		}
	}
}

public sealed class TicksModule : Module<Tick, int, TickerStore>
{
	protected override void Configure(ModuleBuilder<Tick, int, TickerStore> f) =>
		f
			.Events
			.Use(
				(s, request, cancellation) => Seen(
					s.Ticks(int.TryParse(request.LastEventId, out var last) ? last : 0, TimeSpan.FromMilliseconds(250), cancellation)
				)
			)
			.Id(tick => tick.Id.ToString())
			.Name("tick")
			.Retry(TimeSpan.FromSeconds(2))
			.Heartbeat(TimeSpan.FromMilliseconds(60));

	private static async IAsyncEnumerable<Tick> Seen(IAsyncEnumerable<int> ids)
	{
		await foreach (var id in ids)
			yield return new Tick { Id = id };
	}
}

public sealed class HushModule : Module<Hush, int, TickerStore>
{
	protected override void Configure(ModuleBuilder<Hush, int, TickerStore> f) =>
		f.Events.Use((s, cancellation) => Seen(s.Ticks(0, TimeSpan.FromMilliseconds(150), cancellation))).Heartbeat(null);

	private static async IAsyncEnumerable<Hush> Seen(IAsyncEnumerable<int> ids)
	{
		await foreach (var id in ids)
			yield return new Hush { Id = id };
	}
}

public sealed class PhrasesModule : Module<Phrase, int, TickerStore>
{
	protected override void Configure(ModuleBuilder<Phrase, int, TickerStore> f) =>
		f.Events.Use((s, cancellation) => One(s.Says, cancellation)).Fragment(phrase => new HtmlString(phrase.Text));

	private static async IAsyncEnumerable<Phrase> One(string text, [EnumeratorCancellation] CancellationToken cancellation)
	{
		await Task.Yield();
		cancellation.ThrowIfCancellationRequested();
		yield return new Phrase { Id = 1, Text = text };
	}
}
