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

    internal static T InWorkspace<T>(Principal principal, long workspace, Func<T> operation) =>
        principal.Admit(() =>
        {
            if (principal.Workspace != workspace || principal.RuntimeAuthority is not null)
                throw MissingTarget();
            return operation();
        });

    internal static T InAccount<T>(Principal principal, AccountArchive scope, Func<T> operation) =>
        InWorkspace(principal, scope.WorkspaceId, operation);

    private static KeyNotFoundException MissingTarget() => new("The requested archive target was not found.");

    private sealed class RuntimeAdmission : IPrincipalAdmission
    {
        internal static readonly RuntimeAdmission Instance = new();

        public T Admit<T>(Func<T> operation) => operation();

        public PrincipalStreamLease OpenStream() =>
            throw new InvalidOperationException("Archive runtime authority cannot open browser delivery.");
    }
}
