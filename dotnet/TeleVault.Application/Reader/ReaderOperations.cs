using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ReaderOperations(IArchiveMetadata archive, IBinaryStore store, string version, string dataFolder,
    TimeProvider? clock = null)
{
    internal ReaderDashboard Dashboard(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => new ReaderDashboard(
            archive.ReadDashboardAccounts(workspace, principal.ApplicationUser), (clock ?? TimeProvider.System).GetUtcNow()));

    internal ReaderSnapshot Snapshot(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderSnapshot(workspace));

    internal ReaderSnapshot Conversation(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InAccount(principal, scope,
            () => archive.ReadReaderSnapshot(scope.WorkspaceId, (scope.AccountId, chat)));

    internal IReadOnlyList<ReaderAccount> Accounts(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderAccounts(workspace));

    internal ReaderRoster Roster(Principal principal, AccountArchive scope, ReaderRosterCursor? after, int? folder = null, bool archived = false) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderRoster(scope, after, folder, archived));

    internal ReaderChatGroups ChatGroups(Principal principal, AccountArchive scope) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderChatGroups(scope));

    internal ReaderAnchor ResolveMessageLink(Principal principal, AccountArchive scope, TelegramMessageLink link) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ResolveTelegramMessageLink(scope, link));

    internal ReaderEditPreview? PreviousEdit(Principal principal, AccountArchive scope, ReaderAnchor anchor, long current) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadPreviousEdit(scope, anchor, current));

    internal ReaderEditedPage EditedMessages(Principal principal, AccountArchive scope, long chat, string? text, ReaderEditedCursor? after) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadEditedMessages(scope, chat, text, after));

    internal ReaderDeletedPage DeletedMessages(Principal principal, AccountArchive scope, long chat, string? text, ReaderDeletedCursor? after) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadDeletedMessages(scope, chat, text, after));

    internal ReaderTimeline Timeline(Principal principal, AccountArchive scope, long chat, ReaderTimelineQuery query) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderTimeline(scope, chat, query));

    internal ReaderSharedMedia Media(Principal principal, AccountArchive scope, long chat, long? after) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadSharedMedia(scope, chat, after));

    internal ReaderHistory History(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? after) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderHistory(scope, anchor, after));

    internal ReaderHistory Retained(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? observation) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadRetainedObservation(scope, anchor, observation));

    internal ReaderSearchResult Search(Principal principal, AccountArchive scope, ReaderSearchQuery query) =>
        AccessAdmission.InAccount(principal, scope, () => archive.SearchReader(scope, query));

    internal ReaderPreferences ReadPreferences(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderPreferences(workspace));

    internal ReaderPreferences SavePreferences(Principal principal, long workspace, ReaderPreferenceChange change) =>
        change is ReaderPreferenceChange.Location location
            ? AccessAdmission.InAccount(principal, new AccountArchive(workspace, location.Account),
                () => archive.SaveReaderPreferences(workspace, change))
            : AccessAdmission.InWorkspace(principal, workspace, () => archive.SaveReaderPreferences(workspace, change));

    internal ReaderStorage Storage(Principal principal, long workspace)
    {
        AccessAdmission.InWorkspace(principal, workspace, () => true);
        long? free;
        try { free = store.AvailableBytes; }
        catch (IOException) { free = null; }
        return AccessAdmission.InWorkspace(principal, workspace,
            () => new ReaderStorage(dataFolder, free, free is < ArchiveStorageFacts.VolumeReserve, version));
    }

    internal SqliteRuntime ReadRuntime(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, archive.ReadRuntime);

    internal ArchiveReplay ReplayAfter(Principal principal, long workspace, ArchiveCursor cursor) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadArchiveReplay(workspace, cursor));
}

internal sealed record ReaderStorage(string Folder, long? FreeBytes, bool LowSpace, string Version);
