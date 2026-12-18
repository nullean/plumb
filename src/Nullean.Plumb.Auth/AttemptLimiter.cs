namespace Nullean.Plumb.Auth;

/// <summary>
/// Counts what a key (an address, a mailbox) has done in a window and says when it has done too much. A fixed window, in memory: enough to stop a
/// script from trying one password on a thousand accounts, or from filling a stranger's inbox, on one instance. Instances do not share it, so with several the
/// limit is each one's.
/// </summary>
internal sealed class AttemptLimiter
{
	private readonly Lock _gate = new();
	private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _windows = [];

	/// <summary>Counts one more for <paramref name="key"/>; false when that is more than <paramref name="max"/> in <paramref name="window"/>, and then how long to wait.</summary>
	public bool Allow(string key, int max, TimeSpan window, DateTimeOffset now, out TimeSpan retryAfter)
	{
		lock (_gate)
		{
			if (_windows.Count > 10_000)
				Prune(now);
			var (start, count) = _windows.TryGetValue(key, out var current) && now - current.Start < window ? current : (now, 0);
			_windows[key] = (start, ++count);
			retryAfter = start + window - now;
			return count <= max;
		}
	}

	// a window that is over is the same as none: the table does not grow with every address that ever came
	private void Prune(DateTimeOffset now)
	{
		foreach (var key in _windows.Where(w => now - w.Value.Start > TimeSpan.FromHours(2)).Select(w => w.Key).ToArray())
			_ = _windows.Remove(key);
	}
}
