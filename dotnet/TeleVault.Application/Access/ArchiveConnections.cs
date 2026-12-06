using System.Security.Cryptography;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ArchiveConnections(IArchiveMetadata archive)
{
    private readonly Lock _admission = new();
    private readonly Dictionary<Guid, HashSet<ActiveDelivery>> _deliveries = [];
    private readonly Dictionary<Guid, HashSet<CancellationTokenSource>> _sessions = [];

    internal IReadOnlyList<ArchiveConnection> List(Principal owner) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () => archive.ReadArchiveConnections(owner),
            WorkspaceRole.Owner);

    internal CreatedArchiveConnection Create(Principal owner, string name, IReadOnlyList<GrantedChat> chats) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            lock (_admission)
            {
                var connection = archive.CreateArchiveConnection(owner, Guid.NewGuid(),
                    ValidateName(name), Digest(secret), ValidateChats(chats));
                return new CreatedArchiveConnection(connection, secret);
            }
        }, WorkspaceRole.Owner);

    internal ArchiveConnection Update(Principal owner, Guid id, long revision, string name, bool active, IReadOnlyList<GrantedChat> chats) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(revision);
            lock (_admission)
            {
                var saved = archive.UpdateArchiveConnection(owner, id, revision,
                    ValidateName(name), active, active ? ValidateChats(chats) : []);
                if (_deliveries.Remove(id, out var deliveries))
                    foreach (var delivery in deliveries)
                        delivery.Revocation.Cancel();
                if (!active && _sessions.Remove(id, out var sessions))
                    foreach (var session in sessions)
                        session.Cancel();
                return saved;
            }
        }, WorkspaceRole.Owner);

    internal ArchiveReadDelivery<T> ReadForDelivery<T>(string credential,
        Func<ArchiveConnectionIdentity, Principal, long, CancellationToken, T> read,
        Action? validateRelease = null, ArchiveTopicId? topic = null)
    {
        string digest = CredentialDigest(credential);
        ArchiveConnectionIdentity identity;
        WorkspaceAccess access;
        ActiveDelivery activeDelivery;
        lock (_admission)
        {
            (identity, access) = Resolve(digest);
            activeDelivery = new ActiveDelivery(identity.Workspace, identity.Owner, access.Chats, topic, new CancellationTokenSource());
            if (!_deliveries.TryGetValue(identity.Id, out var deliveries))
                _deliveries[identity.Id] = deliveries = [];
            deliveries.Add(activeDelivery);
        }

        var revoked = activeDelivery.Revocation.Token;
        try
        {
            var principal = new Principal(identity.Reader, identity.Workspace, new ReadAdmission(access, revoked));
            var value = read(identity, principal, access.Revision, revoked);
            return new ArchiveReadDelivery<T>(value, revoked, AdmitRelease, Release);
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
                var (_, current) = Resolve(digest);
                if (current.Revision != access.Revision || !current.Chats.SetEquals(access.Chats))
                    throw new ArchiveConnectionUnavailableException();
                validateRelease?.Invoke();
            }
        }

        void Release()
        {
            lock (_admission)
            {
                if (_deliveries.TryGetValue(identity.Id, out var active))
                {
                    active.Remove(activeDelivery);
                    if (active.Count == 0)
                        _deliveries.Remove(identity.Id);
                }
                activeDelivery.Revocation.Dispose();
            }
        }
    }

    internal PrincipalStreamLease OpenClientSession(string credential)
    {
        lock (_admission)
        {
            var (identity, _) = Resolve(CredentialDigest(credential));
            if (!_sessions.TryGetValue(identity.Id, out var sessions))
                _sessions[identity.Id] = sessions = [];
            var revoked = new CancellationTokenSource();
            sessions.Add(revoked);
            return new PrincipalStreamLease(revoked.Token, () =>
            {
                lock (_admission)
                {
                    if (_sessions.TryGetValue(identity.Id, out var active))
                    {
                        active.Remove(revoked);
                        if (active.Count == 0)
                            _sessions.Remove(identity.Id);
                    }
                    revoked.Dispose();
                }
            });
        }
    }

    internal void RevokeTopicAfter(Principal owner, ArchiveTopicId topic, Action forget) =>
        RevokeAfter(forget, delivery => delivery.Workspace == owner.Workspace && delivery.Owner == owner.ApplicationUser &&
            delivery.Topic == topic);

    internal void RevokeAccountAfter(AccountArchive scope, Action erase) =>
        RevokeAfter(erase, delivery => delivery.Workspace == scope.WorkspaceId &&
            delivery.Chats.Any(chat => chat.Account == scope.AccountId));

    private void RevokeAfter(Action mutation, Func<ActiveDelivery, bool> affected)
    {
        lock (_admission)
        {
            mutation();
            foreach (var active in _deliveries.Values.SelectMany(bucket => bucket).Where(affected).ToArray())
                active.Revocation.Cancel();
        }
    }

    private (ArchiveConnectionIdentity Identity, WorkspaceAccess Access) Resolve(string digest)
    {
        var identity = archive.ReadArchiveConnectionIdentity(digest) ?? throw new ArchiveConnectionUnavailableException();
        var access = archive.ReadWorkspaceAccess(identity.Workspace, identity.Reader);
        if (access is not { Role: WorkspaceRole.Reader, Accounts.Count: 0 })
            throw new ArchiveConnectionUnavailableException();
        return (identity, access);
    }

    private static string Digest(string secret) => Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(secret)));

    private static string CredentialDigest(string credential) => credential.Length == 64 && credential.All(char.IsAsciiHexDigitLower)
        ? Digest(credential) : throw new ArchiveConnectionUnavailableException();

    private static string ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string normalized = name.Trim();
        if (normalized.Length is < 1 or > 64 || normalized.Any(char.IsControl))
            throw new ArgumentException("Choose a connection name of up to 64 characters.");
        return normalized;
    }

    private static GrantedChat[] ValidateChats(IReadOnlyList<GrantedChat> chats)
    {
        ArgumentNullException.ThrowIfNull(chats);
        if (chats.Count > 200 || chats.Any(chat => chat.Account <= 0 || chat.Chat <= 0))
            throw new ArgumentException("Choose up to 200 explicit account and chat pairs.");
        return chats.Distinct().OrderBy(chat => chat.Account).ThenBy(chat => chat.Chat).ToArray();
    }

    private sealed class ReadAdmission(WorkspaceAccess access, CancellationToken revoked) : IPrincipalAdmission
    {
        public T Admit<T>(Func<T> operation)
        {
            revoked.ThrowIfCancellationRequested();
            return operation();
        }

        public T Admit<T>(Func<T> operation, ArchiveAccessTarget target, WorkspaceRole role) =>
            Admit(() => role == WorkspaceRole.Reader && target.IsAllowed(access) ? operation() : throw new KeyNotFoundException());

        public PrincipalStreamLease OpenStream() => throw new InvalidOperationException("Archive connections cannot open browser delivery.");
    }

    private sealed record ActiveDelivery(long Workspace, long Owner, IReadOnlySet<GrantedChat> Chats, ArchiveTopicId? Topic,
        CancellationTokenSource Revocation);
}

internal sealed class ArchiveReadDelivery<T>(T content, CancellationToken revoked, Action admit, Action release) : IDisposable
{
    internal T Content { get; } = content;
    internal CancellationToken Revoked { get; } = revoked;
    internal void Admit() => admit();
    public void Dispose() => release();
}
