using System.Security.Cryptography;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ArchiveConnections(IArchiveMetadata archive)
{
    private readonly Lock _admission = new();

    internal IReadOnlyList<ArchiveConnection> List(Principal owner) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () => archive.ReadArchiveConnections(owner.Workspace, owner.ApplicationUser),
            WorkspaceRole.Owner);

    internal CreatedArchiveConnection Create(Principal owner, string name, IReadOnlyList<GrantedChat> chats) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            lock (_admission)
            {
                var connection = archive.CreateArchiveConnection(owner.Workspace, owner.ApplicationUser, Guid.NewGuid(),
                    ValidateName(name), Digest(secret), ValidateChats(chats));
                return new CreatedArchiveConnection(connection, secret);
            }
        }, WorkspaceRole.Owner);

    internal ArchiveConnection Update(Principal owner, Guid id, long revision, string name, bool active, IReadOnlyList<GrantedChat> chats) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(revision);
            lock (_admission)
                return archive.UpdateArchiveConnection(owner.Workspace, owner.ApplicationUser, id, revision,
                    ValidateName(name), active, active ? ValidateChats(chats) : []);
        }, WorkspaceRole.Owner);

    internal T Read<T>(string credential, Func<ArchiveConnectionIdentity, Principal, T> read)
    {
        if (credential.Length != 64 || !credential.All(char.IsAsciiHexDigitLower))
            throw new ArchiveConnectionUnavailableException();
        lock (_admission)
        {
            var identity = archive.ReadArchiveConnectionIdentity(Digest(credential)) ?? throw new ArchiveConnectionUnavailableException();
            var access = archive.ReadWorkspaceAccess(identity.Workspace, identity.Reader);
            if (access is not { Role: WorkspaceRole.Reader, Accounts.Count: 0 })
                throw new ArchiveConnectionUnavailableException();
            return read(identity, new Principal(identity.Reader, identity.Workspace, new ReadAdmission(access)));
        }
    }

    private static string Digest(string secret) => Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(secret)));

    private static string ValidateName(string name)
    {
        string normalized = name.Trim();
        if (normalized.Length is < 1 or > 64 || normalized.Any(char.IsControl))
            throw new ArgumentException("Choose a connection name of up to 64 characters.");
        return normalized;
    }

    private static GrantedChat[] ValidateChats(IReadOnlyList<GrantedChat> chats)
    {
        if (chats.Count > 200 || chats.Any(chat => chat.Account <= 0 || chat.Chat <= 0))
            throw new ArgumentException("Choose up to 200 explicit account and chat pairs.");
        return chats.Distinct().OrderBy(chat => chat.Account).ThenBy(chat => chat.Chat).ToArray();
    }

    private sealed class ReadAdmission(WorkspaceAccess access) : IPrincipalAdmission
    {
        public T Admit<T>(Func<T> operation) => operation();

        public T Admit<T>(Func<T> operation, ArchiveAccessTarget target, WorkspaceRole role) =>
            role == WorkspaceRole.Reader && target.IsAllowed(access) ? operation() : throw new KeyNotFoundException();

        public PrincipalStreamLease OpenStream() => throw new InvalidOperationException("Archive connections cannot open browser delivery.");
    }
}
