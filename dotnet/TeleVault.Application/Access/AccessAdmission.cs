using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal static class AccessAdmission
{
    internal static T InWorkspace<T>(Principal principal, long workspace, Func<T> operation) =>
        principal.Admit(() =>
        {
            if (principal.Workspace != workspace)
                throw new KeyNotFoundException("The requested archive target was not found.");
            return operation();
        });

    internal static T InAccount<T>(Principal principal, AccountArchive scope, Func<T> operation) =>
        InWorkspace(principal, scope.WorkspaceId, operation);
}
