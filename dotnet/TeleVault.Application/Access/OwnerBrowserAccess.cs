using TeleVault.Contracts;
using System.Globalization;
using System.Security.Cryptography;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserAccessExpiredException() : InvalidOperationException("The browser authorization has expired.");
internal sealed class BrowserAccessCapacityException() : InvalidOperationException("Too many browser launches or authorized tabs are open.");

/// <summary>Owns one-use launches and tab grants for one worker run.</summary>
internal sealed class OwnerBrowserAccess(long workspace, TimeProvider clock,
    Func<long, long, WorkspaceAccess?>? resolveMembership = null)
{
    private static readonly TimeSpan LaunchLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromSeconds(43_200);
    private const long LocalOwner = 1;
    private const int LaunchLimit = 32;
    private const int ChallengesPerLaunch = 8;
    private const int GrantLimit = 64;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PendingLaunch> _launches = [];
    private readonly Dictionary<string, GrantState> _grants = [];
    private bool _closed;

    internal string MintLaunchPath()
    {
        string navigation = NewToken(16);
        lock (_gate)
        {
            RequireOpen();
            long now = clock.GetTimestamp();
            foreach (string expired in _launches.Where(entry => Expired(entry.Value.Issued, LaunchLifetime, now))
                         .Select(entry => entry.Key).ToArray())
                _launches.Remove(expired);
            if (_launches.Count >= LaunchLimit)
                throw new BrowserAccessCapacityException();
            _launches.Add(navigation, new PendingLaunch(now));
        }
        return $"/open/{navigation}";
    }

    internal string CreateChallenge(string navigation, string proofDigest)
    {
        if (!IsHex(proofDigest, 64))
            throw new BrowserAccessExpiredException();
        lock (_gate)
        {
            var launch = RequireLaunch(navigation);
            if (launch.ApprovedProof is not null)
                throw new BrowserAccessExpiredException();
            string digest = proofDigest.ToLowerInvariant();
            if (launch.Challenges.TryGetValue(digest, out string? existing))
                return existing;
            if (launch.Challenges.Count >= ChallengesPerLaunch)
                throw new BrowserAccessCapacityException();
            string code;
            do
            {
                code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture);
            } while (launch.Challenges.ContainsValue(code));
            launch.Challenges.Add(digest, code);
            return code;
        }
    }

    internal bool TryApprove(string navigation, string code)
    {
        if (code.Length != 8 || !code.All(char.IsAsciiDigit))
            return false;
        lock (_gate)
        {
            if (!TryFindLaunch(navigation, out var launch) || launch.ApprovedProof is not null)
                return false;
            foreach (var (proof, expected) in launch.Challenges)
            {
                if (!string.Equals(expected, code, StringComparison.Ordinal))
                    continue;
                launch.ApprovedProof = proof;
                launch.Challenges.Clear();
                return true;
            }
            return false;
        }
    }

    internal void CancelLaunch(string navigation)
    {
        lock (_gate)
            _launches.Remove(navigation);
    }

    internal string? Exchange(string navigation, string proof)
    {
        string digest = Digest(proof) ?? throw new BrowserAccessExpiredException();
        lock (_gate)
        {
            var launch = RequireLaunch(navigation);
            if (launch.ApprovedProof is null && launch.Challenges.ContainsKey(digest))
                return null;
            if (!string.Equals(launch.ApprovedProof, digest, StringComparison.Ordinal))
                throw new BrowserAccessExpiredException();
            _launches.Remove(navigation);
            long now = clock.GetTimestamp();

            foreach (string key in _grants.Where(entry => Expired(entry.Value.Issued, GrantLifetime, now)).Select(entry => entry.Key).ToArray())
            {
                var expired = _grants[key];
                _grants.Remove(key);
                _ = expired.Revoked.CancelAsync();
            }
            if (_grants.Count >= GrantLimit)
                throw new BrowserAccessCapacityException();
            var membership = resolveMembership?.Invoke(workspace, LocalOwner);
            if (resolveMembership is not null && membership is null)
                throw new BrowserAccessExpiredException();
            string bearer = NewToken(32);
            _grants.Add(Digest(bearer)!, new GrantState(now, membership?.Revision));
            return bearer;
        }
    }

    internal Principal ResolvePrincipal(string bearer)
    {
        string digest = Digest(bearer) ?? throw new BrowserAccessExpiredException();
        lock (_gate)
            RequireActive(digest);
        return new Principal(LocalOwner, workspace, new GrantAdmission(this, digest));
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
            _launches.Clear();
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

    private void RequireMembership(string digest, GrantState grant, long? account, WorkspaceRole role)
    {
        if (resolveMembership is null)
            return;
        var current = resolveMembership(workspace, LocalOwner);
        if (current is null || current.Revision != grant.MembershipRevision)
        {
            _grants.Remove(digest);
            _ = grant.Revoked.CancelAsync();
            throw new BrowserAccessExpiredException();
        }
        if (current.Role > role || account is { } id && !current.Accounts.Contains(id))
            throw new KeyNotFoundException("The requested archive target was not found.");
    }

    private bool Expired(long issued, TimeSpan lifetime, long now) => clock.GetElapsedTime(issued, now) >= lifetime;

    private PendingLaunch RequireLaunch(string navigation) => TryFindLaunch(navigation, out var launch)
        ? launch : throw new BrowserAccessExpiredException();

    private bool TryFindLaunch(string navigation,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PendingLaunch? launch)
    {
        launch = null;
        return !_closed && IsHex(navigation, 32) && _launches.TryGetValue(navigation, out launch) &&
            !Expired(launch.Issued, LaunchLifetime, clock.GetTimestamp());
    }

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

    private sealed class PendingLaunch(long issued)
    {
        internal long Issued { get; } = issued;
        internal Dictionary<string, string> Challenges { get; } = [];
        internal string? ApprovedProof { get; set; }
    }

    private sealed class GrantAdmission(OwnerBrowserAccess owner, string digest) : IPrincipalAdmission
    {
        public T Admit<T>(Func<T> commit) => Admit(commit, null, WorkspaceRole.Reader);

        public T Admit<T>(Func<T> commit, long? account, WorkspaceRole role)
        {
            lock (owner._gate)
            {
                owner.RequireMembership(digest, owner.RequireActive(digest), account, role);
                return commit();
            }
        }

        public PrincipalStreamLease OpenStream()
        {
            lock (owner._gate)
            {
                var active = owner.RequireActive(digest);
                owner.RequireMembership(digest, active, null, WorkspaceRole.Reader);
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

    private sealed class GrantState(long issued, long? membershipRevision)
    {
        internal long Issued { get; } = issued;
        internal long? MembershipRevision { get; } = membershipRevision;
        internal int Streams { get; set; }
        internal CancellationTokenSource Revoked { get; } = new();
    }
}
