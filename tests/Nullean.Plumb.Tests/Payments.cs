using System.Collections.Concurrent;

namespace Nullean.Plumb.Tests;

public sealed record Payment
{
	public int Id { get; init; }
	public int Amount { get; init; }
}

public sealed class PaymentStore
{
	private int _created;

	public int Created => _created;

	public int Refunds { get; private set; }

	public bool Fail { get; set; }

	/// <summary>When set, a refund waits for it.</summary>
	public TaskCompletionSource? Gate { get; set; }

	public TaskCompletionSource Entered { get; } = new();

	public Payment Add(Payment payment) =>
		Fail ? throw new ConstraintViolationException([Violation.Error("Amount", "No.")]) : payment with { Id = Interlocked.Increment(ref _created) };

	public async ValueTask<bool> Refund(CancellationToken cancellation)
	{
		Entered.TrySetResult();
		if (Gate is { } gate)
			await gate.Task.WaitAsync(cancellation);
		Refunds++;
		return true;
	}
}

public sealed class MemoryIdempotency : IIdempotencyStore
{
	public ConcurrentDictionary<string, IdempotencyEntry> Keys { get; } = new();

	public ValueTask<IdempotencyEntry?> ClaimAsync(string key, string fingerprint, CancellationToken cancellation)
	{
		var claim = new IdempotencyEntry(fingerprint, null);
		var held = Keys.GetOrAdd(key, claim);
		return new(ReferenceEquals(held, claim) ? null : held);
	}

	public ValueTask CompleteAsync(string key, IdempotencyEntry entry, CancellationToken cancellation)
	{
		Keys[key] = entry;
		return default;
	}

	public ValueTask ReleaseAsync(string key, CancellationToken cancellation)
	{
		_ = Keys.TryRemove(key, out _);
		return default;
	}
}

[GenerateClient]
public sealed class PaymentsModule : Module<Payment, int, PaymentStore>
{
	protected override void Configure(ModuleBuilder<Payment, int, PaymentStore> f)
	{
		f.Show.Use((_, id) => new Payment { Id = id });
		f.Create.Use((s, payment) => s.Add(payment)).Idempotent();
		f.Action("refund").UseAsync((s, _, cancellation) => s.Refund(cancellation)).Idempotent();
		f.Action("ping").Use((_, _) => true);
	}
}
