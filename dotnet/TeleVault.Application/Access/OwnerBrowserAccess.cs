using TeleVault.Contracts;
using System.Security.Cryptography;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserAccessExpiredException() : InvalidOperationException("The browser authorization has expired.");
internal sealed class BrowserAccessCapacityException() : InvalidOperationException("Too many browser launches or authorized tabs are open.");

/// <summary>Owns authenticated tab grants for one worker run.</summary>
internal sealed class OwnerBrowserAccess(long workspace, TimeProvider clock,
    Func<long, long, WorkspaceAccess?>? resolveMembership = null)
{
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromSeconds(43_200);
    private const long LocalOwner = 1;
    private const int GrantLimit = 64;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, GrantState> _grants = [];
    private bool _closed;

    internal long Workspace => workspace;

    internal string IssueGrant(long applicationUser = LocalOwner, long? verifiedReaderRevision = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationUser);
        lock (_gate)
        {
            RequireOpen();
            long now = clock.GetTimestamp();

            foreach (string key in _grants.Where(entry => Expired(entry.Value.Issued, GrantLifetime, now)).Select(entry => entry.Key).ToArray())
            {
                var expired = _grants[key];
                _grants.Remove(key);
                _ = expired.Revoked.CancelAsync();
            }
            if (_grants.Count >= GrantLimit)
                throw new BrowserAccessCapacityException();
            var membership = resolveMembership?.Invoke(workspace, applicationUser);
            if (membership is null && (resolveMembership is not null || applicationUser != LocalOwner))
                throw new BrowserAccessExpiredException();
            if (verifiedReaderRevision is { } revision &&
                (membership?.Role != WorkspaceRole.Reader || membership.Revision != revision))
                throw new BrowserAccessExpiredException();
            string bearer = NewToken(32);
            _grants.Add(Digest(bearer)!, new GrantState(applicationUser, now, membership?.Revision));
            return bearer;
        }
    }

    internal Principal ResolvePrincipal(string bearer)
    {
        string digest = Digest(bearer) ?? throw new BrowserAccessExpiredException();
        lock (_gate)
        {
            var grant = RequireActive(digest);
            return new Principal(grant.ApplicationUser, workspace, new GrantAdmission(this, digest), membershipRevision: grant.MembershipRevision);
        }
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

    internal void RevokeUser(long applicationUser)
    {
        lock (_gate)
        {
            foreach (var entry in _grants.Where(entry => entry.Value.ApplicationUser == applicationUser).ToArray())
            {
                _grants.Remove(entry.Key);
                _ = entry.Value.Revoked.CancelAsync();
            }
        }
    }

    internal void Close() => RevokeAll(close: true);

    internal void RevokeAll(bool close = false)
    {
        GrantState[] active;
        lock (_gate)
        {
            _closed |= close;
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

    private void RequireMembership(string digest, GrantState grant, ArchiveAccessTarget target, WorkspaceRole role)
    {
        if (resolveMembership is null)
            return;
        var current = resolveMembership(workspace, grant.ApplicationUser);
        if (current is null || current.Revision != grant.MembershipRevision)
        {
            _grants.Remove(digest);
            _ = grant.Revoked.CancelAsync();
            throw new BrowserAccessExpiredException();
        }
        if (current.Role > role || !target.IsAllowed(current))
            throw new KeyNotFoundException("The requested archive target was not found.");
    }

    private bool Expired(long issued, TimeSpan lifetime, long now) => clock.GetElapsedTime(issued, now) >= lifetime;

    private static string NewToken(int length) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(length));
    private static bool IsHex(string value, int length) => value.Length == length && value.All(char.IsAsciiHexDigit);

    private static string? Digest(string token)
    {
        if (!IsHex(token, 64))
            return null;
        Span<byte> secret = stackalloc byte[32];
        Convert.FromHexString(token, secret, out _, out _);
        try { return Convert.ToHexStringLower(SHA256.HashData(secret)); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    private sealed class GrantAdmission(OwnerBrowserAccess owner, string digest) : IPrincipalAdmission
    {
        public T Admit<T>(Func<T> commit) => Admit(commit, default, WorkspaceRole.Reader);

        public T Admit<T>(Func<T> commit, ArchiveAccessTarget target, WorkspaceRole role)
        {
            lock (owner._gate)
            {
                owner.RequireMembership(digest, owner.RequireActive(digest), target, role);
                return commit();
            }
        }

        public PrincipalStreamLease OpenStream()
        {
            lock (owner._gate)
            {
                var active = owner.RequireActive(digest);
                owner.RequireMembership(digest, active, default, WorkspaceRole.Reader);
                if (active.Streams >= 4)
                    throw new BrowserAccessCapacityException();
                active.Streams++;
                return new PrincipalStreamLease(active.Revoked.Token, () =>
                {
                    lock (owner._gate)
                        active.Streams--;
                });
            }
        }
    }

    private sealed class GrantState(long applicationUser, long issued, long? membershipRevision)
    {
        internal long ApplicationUser { get; } = applicationUser;
        internal long Issued { get; } = issued;
        internal long? MembershipRevision { get; } = membershipRevision;
        internal int Streams { get; set; }
        internal CancellationTokenSource Revoked { get; } = new();
    }
}
