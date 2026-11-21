using System.Security.Cryptography;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserAccessExpiredException() : InvalidOperationException("The browser authorization has expired.");
internal sealed class BrowserAccessCapacityException() : InvalidOperationException("Too many browser launches or authorized tabs are open.");

/// <summary>Owns one-use launches and tab grants for one worker run.</summary>
internal sealed class OwnerBrowserAccess(long workspace, TimeProvider clock)
{
    private static readonly TimeSpan BootstrapLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromSeconds(43_200);
    private const int BootstrapLimit = 32;
    private const int GrantLimit = 64;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _bootstraps = [];
    private readonly Dictionary<string, GrantState> _grants = [];
    private bool _closed;

    internal string MintLaunchPath()
    {
        string bootstrap = NewToken(32);
        string navigation = NewToken(16);
        lock (_gate)
        {
            RequireOpen();
            long now = clock.GetTimestamp();
            RemoveExpired(_bootstraps, BootstrapLifetime, now);
            if (_bootstraps.Count >= BootstrapLimit)
                throw new BrowserAccessCapacityException();
            _bootstraps.Add(Digest(bootstrap)!, now);
        }
        return $"/open/{navigation}#{bootstrap}";
    }

    internal string Exchange(string bootstrap)
    {
        string digest = Digest(bootstrap) ?? throw new BrowserAccessExpiredException();
        lock (_gate)
        {
            RequireOpen();
            long now = clock.GetTimestamp();
            if (!_bootstraps.Remove(digest, out long issued) || Expired(issued, BootstrapLifetime, now))
                throw new BrowserAccessExpiredException();

            foreach (string key in _grants.Where(entry => Expired(entry.Value.Issued, GrantLifetime, now)).Select(entry => entry.Key).ToArray())
            {
                var expired = _grants[key];
                _grants.Remove(key);
                _ = expired.Revoked.CancelAsync();
            }
            if (_grants.Count >= GrantLimit)
                throw new BrowserAccessCapacityException();
            string bearer = NewToken(32);
            _grants.Add(Digest(bearer)!, new GrantState(now));
            return bearer;
        }
    }

    internal Grant Authorize(string bearer)
    {
        string digest = Digest(bearer) ?? throw new BrowserAccessExpiredException();
        lock (_gate)
            RequireActive(digest);
        return new Grant(this, digest);
    }

    internal void Revoke(string bearer)
    {
        string digest = Digest(bearer) ?? throw new BrowserAccessExpiredException();
        GrantState? revoked;
        lock (_gate)
            _grants.Remove(digest, out revoked);
        if (revoked is not null)
            _ = revoked.Revoked.CancelAsync();
    }

    internal void Close()
    {
        GrantState[] active;
        lock (_gate)
        {
            _closed = true;
            _bootstraps.Clear();
            active = _grants.Values.ToArray();
            _grants.Clear();
        }
        foreach (var grant in active)
            _ = grant.Revoked.CancelAsync();
    }

    private void RequireOpen()
    {
        if (_closed)
            throw new BrowserAccessExpiredException();
    }

    private GrantState RequireActive(string digest)
    {
        RequireOpen();
        if (!_grants.TryGetValue(digest, out var grant) || Expired(grant.Issued, GrantLifetime, clock.GetTimestamp()))
            throw new BrowserAccessExpiredException();
        return grant;
    }

    private bool Expired(long issued, TimeSpan lifetime, long now) => clock.GetElapsedTime(issued, now) >= lifetime;

    private void RemoveExpired(Dictionary<string, long> entries, TimeSpan lifetime, long now)
    {
        foreach (string key in entries.Where(entry => Expired(entry.Value, lifetime, now)).Select(entry => entry.Key).ToArray())
            entries.Remove(key);
    }

    private static string NewToken(int length) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(length));

    private static string? Digest(string token)
    {
        if (token.Length != 64 || !token.All(char.IsAsciiHexDigit))
            return null;
        Span<byte> secret = stackalloc byte[32];
        Convert.FromHexString(token, secret, out _, out _);
        try { return Convert.ToHexStringLower(SHA256.HashData(secret)); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    internal sealed class Grant(OwnerBrowserAccess owner, string digest)
    {
        internal long Workspace { get; } = owner.Workspace;

        /// <summary>Holds the grant active through a local admission or commit. External I/O runs outside the permit.</summary>
        internal T Admit<T>(Func<T> commit)
        {
            lock (owner._gate)
            {
                owner.RequireActive(digest);
                return commit();
            }
        }

        internal EventStreamLease OpenEventStream()
        {
            lock (owner._gate)
            {
                var active = owner.RequireActive(digest);
                if (active.Streams >= 4)
                    throw new BrowserAccessCapacityException();
                active.Streams++;
                return new EventStreamLease(active.Revoked.Token, () =>
                {
                    lock (owner._gate)
                        active.Streams--;
                });
            }
        }
    }

    internal sealed class EventStreamLease(CancellationToken revoked, Action release) : IDisposable
    {
        private Action? _release = release;
        internal CancellationToken Revoked { get; } = revoked;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private sealed class GrantState(long issued)
    {
        internal long Issued { get; } = issued;
        internal int Streams { get; set; }
        internal CancellationTokenSource Revoked { get; } = new();
    }

    private long Workspace { get; } = workspace;
}
