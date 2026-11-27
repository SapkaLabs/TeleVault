namespace TeleVault.Worker.Storage;

/// <summary>Measures recently committed download bytes and the time of the last chunk.</summary>
internal sealed class RecentMediaDownloads(TimeProvider clock)
{
    private const int WindowSeconds = 30;
    private const int AccountLimit = 256;
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountArchive, AccountSamples> _accounts = [];
    private readonly long _origin = clock.GetTimestamp();

    internal void Record(LiveCaptureAuthority authority, int bytes)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(authority.Scope, out var account) || account.Authority != authority)
            {
                if (_accounts.Count >= AccountLimit && !_accounts.ContainsKey(authority.Scope))
                    _accounts.Remove(_accounts.MinBy(row => row.Value.LastChunk).Key);
                _accounts[authority.Scope] = account = new(authority);
            }
            long now = clock.GetTimestamp();
            long second = Second(now);
            int slot = (int)(second % WindowSeconds);
            ref var bucket = ref account.Buckets[slot];
            bucket = (second, (bucket.Second == second ? bucket.Bytes : 0) + bytes);
            account.LastChunk = now;
        }
    }

    internal (long BytesPerSecond, DateTimeOffset? LastDataAt) Read(LiveCaptureAuthority authority)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(authority.Scope, out var account) || account.Authority != authority)
                return default;
            long now = clock.GetTimestamp();
            long second = Second(now);
            long bytes = account.Buckets.Where(bucket => second - bucket.Second < WindowSeconds).Sum(bucket => bucket.Bytes);
            return (bytes / WindowSeconds, clock.GetUtcNow() - clock.GetElapsedTime(account.LastChunk, now));
        }
    }

    private long Second(long now) => clock.GetElapsedTime(_origin, now).Ticks / TimeSpan.TicksPerSecond;

    private sealed record AccountSamples(LiveCaptureAuthority Authority)
    {
        internal (long Second, long Bytes)[] Buckets { get; } = new (long, long)[WindowSeconds];
        internal long LastChunk { get; set; }
    }
}
