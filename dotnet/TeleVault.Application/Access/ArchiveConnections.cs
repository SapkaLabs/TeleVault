using System.Security.Cryptography;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ArchiveConnections(IArchiveMetadata archive)
{
    private readonly Lock _admission = new();
    private readonly HashSet<ActiveDelivery> _deliveries = [];
    private readonly Dictionary<Guid, HashSet<CancellationTokenSource>> _sessions = [];

    internal ArchiveSourceSettings Settings(Principal owner) =>
        Manage(owner, () => archive.ReadArchiveSourceSettings(owner));

    internal string IssueToken(Principal owner) => Manage(owner, () =>
    {
        string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        ReplaceToken(owner, Guid.NewGuid(), Digest(secret));
        return secret;
    });

    internal void RevokeToken(Principal owner) => Manage(owner, () =>
    {
        ReplaceToken(owner, Guid.Empty, null);
        return true;
    });

    internal bool SetDefault(Principal owner, bool enabled) => Manage(owner, () =>
    {
        lock (_admission)
        {
            if (archive.SetDefaultArchiveSource(owner, enabled))
                CancelSourceDeliveries(owner, ArchiveSourceId.Default);
            return enabled;
        }
    });

    internal ArchiveSource Create(Principal owner, string name, IReadOnlyList<GrantedChat> chats) =>
        Save(owner, new(Guid.NewGuid()), null, name, chats);

    internal ArchiveSource Update(Principal owner, Guid id, long revision, string name, IReadOnlyList<GrantedChat> chats)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        return Save(owner, new(id), revision, name, chats);
    }

    private ArchiveSource Save(Principal owner, ArchiveSourceId id, long? revision, string name, IReadOnlyList<GrantedChat> chats) =>
        Manage(owner, () =>
        {
            lock (_admission)
            {
                var source = archive.SaveArchiveSource(owner, id.Value, revision, ValidateName(name), ValidateChats(chats));
                CancelSourceDeliveries(owner, id);
                return source;
            }
        });

    private void CancelSourceDeliveries(Principal owner, ArchiveSourceId source) =>
        CancelDeliveries(delivery => delivery.Token.Workspace == owner.Workspace && delivery.Token.User == owner.ApplicationUser &&
            (delivery.Source is null || delivery.Source == source));

    private void ReplaceToken(Principal owner, Guid token, string? digest)
    {
        lock (_admission)
        {
            Guid previous = archive.SetArchiveMcpToken(owner, token, digest);
            CancelDeliveries(delivery => delivery.Token.Id == previous);
            if (_sessions.Remove(previous, out var sessions))
                foreach (var session in sessions)
                    session.Cancel();
        }
    }

    internal ArchiveReadDelivery<T> DiscoverForDelivery<T>(string credential, Func<IReadOnlyList<ArchiveSourceSummary>, T> describe) =>
        ReadForDelivery(credential, null, (token, _, _, _) => describe(archive.DiscoverArchiveSources(token)), null, null);

    internal ArchiveReadDelivery<T> ReadSourceForDelivery<T>(string credential, ArchiveSourceId source,
        Func<ArchiveSourceIdentity, Principal, CancellationToken, T> read, Action? validateRelease = null,
        ArchiveTopicId? topic = null) =>
        ReadForDelivery(credential, source, (_, identity, principal, revoked) => read(identity!, principal, revoked),
            validateRelease, topic);

    private ArchiveReadDelivery<T> ReadForDelivery<T>(string credential, ArchiveSourceId? source,
        Func<ArchiveMcpToken, ArchiveSourceIdentity?, Principal, CancellationToken, T> read,
        Action? validateRelease, ArchiveTopicId? topic)
    {
        string digest = CredentialDigest(credential);
        ActiveDelivery active;
        ArchiveSourceIdentity? identity;
        lock (_admission)
        {
            var token = Resolve(digest);
            var scope = source is { } selected ? archive.ReadArchiveSourceAccess(token, selected) : default;
            identity = scope.Identity;
            active = new ActiveDelivery(token, source, scope.Access, topic, new CancellationTokenSource());
            _deliveries.Add(active);
        }

        var revoked = active.Revocation.Token;
        try
        {
            var principal = new Principal(active.Token.User, active.Token.Workspace, new ReadAdmission(active.Access, revoked));
            return new ArchiveReadDelivery<T>(read(active.Token, identity, principal, revoked), revoked, AdmitRelease, Release);
        }
        catch
        {
            Release();
            if (revoked.IsCancellationRequested)
                throw new ArchiveConnectionUnavailableException();
            throw;
        }

        void AdmitRelease()
        {
            lock (_admission)
            {
                revoked.ThrowIfCancellationRequested();
                if (Resolve(digest) != active.Token)
                    throw new ArchiveConnectionUnavailableException();
                if (source is { } selected)
                {
                    var (_, current) = archive.ReadArchiveSourceAccess(active.Token, selected);
                    if (current.Revision != active.Access!.Revision || !current.Chats.SetEquals(active.Access.Chats))
                        throw new ArchiveConnectionUnavailableException();
                }
                validateRelease?.Invoke();
            }
        }

        void Release()
        {
            lock (_admission)
            {
                _deliveries.Remove(active);
                active.Revocation.Dispose();
            }
        }
    }

    internal PrincipalStreamLease OpenClientSession(string credential)
    {
        lock (_admission)
        {
            var token = Resolve(CredentialDigest(credential));
            if (!_sessions.TryGetValue(token.Id, out var sessions))
                _sessions[token.Id] = sessions = [];
            var revoked = new CancellationTokenSource();
            sessions.Add(revoked);
            return new PrincipalStreamLease(revoked.Token, () =>
            {
                lock (_admission)
                {
                    if (_sessions.TryGetValue(token.Id, out var active))
                    {
                        active.Remove(revoked);
                        if (active.Count == 0)
                            _sessions.Remove(token.Id);
                    }
                    revoked.Dispose();
                }
            });
        }
    }

    internal void RevokeTopicAfter(Principal owner, ArchiveTopicId topic, Action forget) =>
        RevokeAfter(forget, delivery => delivery.Token.Workspace == owner.Workspace && delivery.Token.User == owner.ApplicationUser &&
            delivery.Topic == topic);

    internal void RevokeAccountAfter(AccountArchive scope, Action erase) =>
        RevokeAfter(erase, delivery => delivery.Token.Workspace == scope.WorkspaceId &&
            delivery.Access?.Chats.Any(chat => chat.Account == scope.AccountId) == true);

    private void RevokeAfter(Action mutation, Func<ActiveDelivery, bool> affected)
    {
        lock (_admission)
        {
            mutation();
            CancelDeliveries(affected);
        }
    }

    private void CancelDeliveries(Func<ActiveDelivery, bool> affected)
    {
        foreach (var active in _deliveries.Where(affected))
            active.Revocation.Cancel();
    }

    private ArchiveMcpToken Resolve(string digest) =>
        archive.ReadArchiveMcpToken(digest) ?? throw new ArchiveConnectionUnavailableException();

    private static T Manage<T>(Principal owner, Func<T> operation) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, operation, WorkspaceRole.Owner);

    private static string Digest(string secret) => Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(secret)));

    private static string CredentialDigest(string credential) => credential.Length == 64 && credential.All(char.IsAsciiHexDigitLower)
        ? Digest(credential) : throw new ArchiveConnectionUnavailableException();

    private static string ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string normalized = name.Trim();
        if (normalized.Length is < 1 or > 64 || normalized.Any(char.IsControl) ||
            normalized.Equals(ArchiveSourceId.DefaultName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a custom source name of up to 64 characters.");
        return normalized;
    }

    private static GrantedChat[] ValidateChats(IReadOnlyList<GrantedChat> chats)
    {
        ArgumentNullException.ThrowIfNull(chats);
        if (chats.Count > 200 || chats.Any(chat => chat.Account <= 0 || chat.Chat <= 0))
            throw new ArgumentException("Choose up to 200 explicit account and chat pairs.");
        return chats.Distinct().OrderBy(chat => chat.Account).ThenBy(chat => chat.Chat).ToArray();
    }

    private sealed class ReadAdmission(WorkspaceAccess? access, CancellationToken revoked) : IPrincipalAdmission
    {
        public T Admit<T>(Func<T> operation)
        {
            revoked.ThrowIfCancellationRequested();
            return operation();
        }

        public T Admit<T>(Func<T> operation, ArchiveAccessTarget target, WorkspaceRole role) =>
            Admit(() => role == WorkspaceRole.Reader && access is not null && target.IsAllowed(access)
                ? operation() : throw new KeyNotFoundException());

        public PrincipalStreamLease OpenStream() => throw new InvalidOperationException("Archive MCP cannot open browser delivery.");
    }

    private sealed record ActiveDelivery(ArchiveMcpToken Token, ArchiveSourceId? Source, WorkspaceAccess? Access, ArchiveTopicId? Topic,
        CancellationTokenSource Revocation);
}

internal sealed class ArchiveReadDelivery<T>(T content, CancellationToken revoked, Action admit, Action release) : IDisposable
{
    internal T Content { get; } = content;
    internal CancellationToken Revoked { get; } = revoked;
    internal void Admit() => admit();
    public void Dispose() => release();
}
