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
    private readonly Dictionary<string, long> _grants = [];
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

            RemoveExpired(_grants, GrantLifetime, now);
            if (_grants.Count >= GrantLimit)
                throw new BrowserAccessCapacityException();
            string bearer = NewToken(32);
            _grants.Add(Digest(bearer)!, now);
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
        lock (_gate)
            _grants.Remove(digest);
    }

    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _bootstraps.Clear();
            _grants.Clear();
        }
    }

    private void RequireOpen()
    {
        if (_closed)
            throw new BrowserAccessExpiredException();
    }

    private void RequireActive(string digest)
    {
        RequireOpen();
        if (!_grants.TryGetValue(digest, out long issued) || Expired(issued, GrantLifetime, clock.GetTimestamp()))
            throw new BrowserAccessExpiredException();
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
    }

    private long Workspace { get; } = workspace;
}
