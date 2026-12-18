using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Threading.Channels;

namespace Nullean.Plumb;

/// <summary>What a write did to an item.</summary>
public enum ChangeKind
{
	Created,
	Updated,
	Deleted,
	/// <summary>An action ran; <see cref="Change{T}.Action"/> says which.</summary>
	Acted
}

/// <summary>
/// A write Plumb performed for a module, published once it succeeded. <see cref="Item"/> is what the call returned (the stored item for
/// a create, update or patch), and <c>null</c> for a delete or an action that returns nothing.
/// </summary>
public sealed record Change<T>(ChangeKind Kind, string? Id, T? Item, string? Action, ClaimsPrincipal User, DateTimeOffset At) where T : class
{
	/// <summary>Whose change it was, when the app has tenants (<c>WithTenants</c>): the tenant of the request that made it. Null for an app without them.</summary>
	public string? Tenant { get; init; }
}

public static class ChangeFeedExtensions
{
	/// <summary>The changes of one tenant only, from now on: what a consumer that serves a tenant (a search index per customer, a webhook) wants of a feed that carries all of them.</summary>
	public static IAsyncEnumerable<Change<T>> Watch<T>(this IChangeFeed<T> feed, string tenant, CancellationToken cancellation = default) where T : class =>
		Only(feed.Watch(cancellation), tenant); // watching begins here, as for the feed itself, and not when the first change is read

	private static async IAsyncEnumerable<Change<T>> Only<T>(IAsyncEnumerable<Change<T>> changes, string tenant) where T : class
	{
		await foreach (var change in changes.ConfigureAwait(false))
		{
			if (string.Equals(change.Tenant, tenant, StringComparison.Ordinal))
				yield return change;
		}
	}
}

/// <summary>
/// Every change Plumb makes for the module of <typeparamref name="T"/>, in this process: <c>await foreach (var change in feed.Watch(token))</c>
/// for a consumer that lives as long as the host (a cache eviction, an audit row, a search index, an outbound webhook), or
/// <see cref="Subscribe"/> for a callback. With several instances each sees only its own writes; put a message bus behind a subscriber
/// to carry them further.
/// </summary>
public interface IChangeFeed<T> where T : class
{
	/// <summary>Changes from now on, until <paramref name="cancellation"/> is cancelled. Nothing is replayed.</summary>
	IAsyncEnumerable<Change<T>> Watch(CancellationToken cancellation = default);

	/// <summary>Calls <paramref name="onChange"/> for each change from now on, until the subscription is disposed. A callback that throws is ignored.</summary>
	IDisposable Subscribe(Func<Change<T>, ValueTask> onChange);
}

/// <summary>The change feed of each module, which <see cref="ChangeFeeds.For{T}"/> finds by the type of its item.</summary>
public sealed class ChangeFeeds
{
	private readonly ConcurrentDictionary<Type, object> _feeds = new();

	public IChangeFeed<T> For<T>() where T : class => Feed<T>();

	/// <summary>Told of every change of every module, by the type of its item, its id and its tenant: for what has no type to name (the MCP server's resource subscriptions).</summary>
	internal event Action<Type, string?, string?>? Changed;

	internal void Publish<T>(Change<T> change) where T : class
	{
		Feed<T>().Publish(change);
		Changed?.Invoke(typeof(T), change.Id, change.Tenant);
	}

	private ChangeFeed<T> Feed<T>() where T : class => (ChangeFeed<T>)_feeds.GetOrAdd(typeof(T), static _ => new ChangeFeed<T>());
}

internal sealed class ChangeFeed<T> : IChangeFeed<T> where T : class
{
	private readonly ConcurrentDictionary<Channel<Change<T>>, byte> _watchers = new();

	public void Publish(Change<T> change)
	{
		foreach (var (channel, _) in _watchers)
			_ = channel.Writer.TryWrite(change);
	}

	// opened here and not when the first change is read, so nothing between the call and the loop is lost
	public IAsyncEnumerable<Change<T>> Watch(CancellationToken cancellation = default) => Read(Open(), cancellation);

	private async IAsyncEnumerable<Change<T>> Read(Channel<Change<T>> channel, [EnumeratorCancellation] CancellationToken cancellation)
	{
		try
		{
			await foreach (var change in channel.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
				yield return change;
		}
		finally
		{
			_ = _watchers.TryRemove(channel, out _);
		}
	}

	public IDisposable Subscribe(Func<Change<T>, ValueTask> onChange)
	{
		var source = new CancellationTokenSource();
		var changes = Watch(source.Token);
		_ = Task.Run(
			async () =>
			{
				try
				{
					await foreach (var change in changes.ConfigureAwait(false))
					{
						try
						{
							await onChange(change).ConfigureAwait(false);
						}
						catch (Exception e) when (e is not OperationCanceledException)
						{
							// one change a subscriber cannot take does not end the rest
						}
					}
				}
				catch (OperationCanceledException) { }
			},
			CancellationToken.None
		);
		return new Stop(source);
	}

	// a subscriber that cannot keep up loses the oldest changes rather than holding memory or slowing a write down
	private Channel<Change<T>> Open()
	{
		var channel = Channel.CreateBounded<Change<T>>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
		_ = _watchers.TryAdd(channel, 0);
		return channel;
	}

	private sealed class Stop(CancellationTokenSource source) : IDisposable
	{
		public void Dispose()
		{
			source.Cancel();
			source.Dispose();
		}
	}
}
