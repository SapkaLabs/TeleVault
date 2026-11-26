using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal static class AccessAdmission
{
    private const long ArchiveRuntimeUser = long.MaxValue;

    internal static Principal ResolveRuntime(LiveCaptureAuthority authority) =>
        new(ArchiveRuntimeUser, authority.Scope.WorkspaceId, RuntimeAdmission.Instance, authority);

    internal static T InRuntime<T>(Principal principal, LiveCaptureAuthority authority, Func<T> operation) =>
        principal.Admit(() =>
        {
            if (principal.RuntimeAuthority != authority)
                throw MissingTarget();
            return operation();
        });

    internal static T InWorkspace<T>(Principal principal, long workspace, Func<T> operation,
        WorkspaceRole role = WorkspaceRole.Reader) =>
        Admit(principal, workspace, default, operation, role);

    internal static T InAccount<T>(Principal principal, AccountArchive scope, Func<T> operation,
        WorkspaceRole role = WorkspaceRole.Reader) =>
        Admit(principal, scope.WorkspaceId, ArchiveAccessTarget.WholeAccount(scope.AccountId), operation, role);

    // The operation must filter its result to the reader's granted chats.
    internal static T InVisibleAccount<T>(Principal principal, AccountArchive scope, Func<T> operation) =>
        Admit(principal, scope.WorkspaceId, ArchiveAccessTarget.VisibleAccount(scope.AccountId), operation, WorkspaceRole.Reader);

    internal static T InChat<T>(Principal principal, AccountArchive scope, long chat, Func<T> operation) =>
        Admit(principal, scope.WorkspaceId, ArchiveAccessTarget.Chat(scope.AccountId, chat), operation, WorkspaceRole.Reader);

    private static T Admit<T>(Principal principal, long workspace, ArchiveAccessTarget target, Func<T> operation, WorkspaceRole role)
    {
        if (principal.Workspace != workspace || principal.RuntimeAuthority is not null)
        {
            // A revoked caller must still receive the same revocation result for any target.
            return principal.Admit<T>(() => throw MissingTarget());
        }
        return principal.Admit(operation, target, role);
    }

    private static KeyNotFoundException MissingTarget() => new("The requested archive target was not found.");

    private sealed class RuntimeAdmission : IPrincipalAdmission
    {
        internal static readonly RuntimeAdmission Instance = new();

        public T Admit<T>(Func<T> operation) => operation();

        public PrincipalStreamLease OpenStream() =>
            throw new InvalidOperationException("Archive runtime authority cannot open browser delivery.");
    }
}
