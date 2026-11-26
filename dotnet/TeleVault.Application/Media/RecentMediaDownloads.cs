namespace TeleVault.Worker.Storage;

/// <summary>Measures recently committed download bytes and the time of the last chunk.</summary>
internal sealed class RecentMediaDownloads(TimeProvider clock)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountArchive, AccountSamples> _accounts = [];

    internal void Record(LiveCaptureAuthority authority, int bytes)
    {
        lock (_gate)
        {
            if (!_accounts.TryGetValue(authority.Scope, out var account) || account.Authority != authority)
                _accounts[authority.Scope] = account = new(authority);
            long now = clock.GetTimestamp();
            Expire(account, now);
            account.Chunks.Enqueue((now, bytes));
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
            Expire(account, now);
            return (account.Chunks.Sum(chunk => (long)chunk.Bytes) / (long)Window.TotalSeconds,
                clock.GetUtcNow() - clock.GetElapsedTime(account.LastChunk, now));
        }
    }

    private void Expire(AccountSamples account, long now)
    {
        while (account.Chunks.TryPeek(out var first) && clock.GetElapsedTime(first.At, now) >= Window)
            account.Chunks.Dequeue();
    }

    private sealed record AccountSamples(LiveCaptureAuthority Authority)
    {
        internal Queue<(long At, int Bytes)> Chunks { get; } = new();
        internal long LastChunk { get; set; }
    }
}
