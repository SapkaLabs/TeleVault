using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class CapturePolicyOperations(IArchiveMetadata archive)
{
    internal TelegramCatalogResponse ReadSelection(Principal grant, AccountArchive scope, long after, string search)
    {
        var (name, page) = AccessAdmission.InAccount(grant, scope, () =>
        {
            var account = archive.ReadTelegramAccount(scope)
                ?? throw new KeyNotFoundException("The Telegram account was not found.");
            return (account.Name, archive.ReadTelegramCatalog(scope, after, search));
        }, WorkspaceRole.Operator);
        var chats = page.Chats.Select(chat => new TelegramChatResponse(scope.AccountId, name, chat.Id, chat.Name, chat.Selected,
            page.Revisions.Desired, page.Revisions.Applied, chat.Peer?.Kind switch
            {
                TelegramPeerKind.User => "person",
                TelegramPeerKind.Group => "group",
                TelegramPeerKind.Channel => "channel",
                _ => null,
            })).ToArray();
        return AccessAdmission.InAccount(grant, scope, () => new TelegramCatalogResponse(page.Revisions, chats, page.Next), WorkspaceRole.Operator);
    }

    internal TelegramPolicyRevisions SaveSelection(Principal grant, AccountArchive scope, long expected, IReadOnlyList<TelegramSelectionEdit> edits) =>
        AccessAdmission.InAccount(grant, scope, () => archive.TrySetTelegramSelection(scope, expected, edits), WorkspaceRole.Operator)
        ?? throw new TelegramAccountConflictException();
}
