using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public void BeginArchiveErasure(AccountArchive scope, long actor, long revision, string confirmation) => Write(db =>
    {
        var account = Account(db, scope, includeControl: true) ?? throw MissingTarget();
        var authorization = Authorization(account);
        if (authorization.Phase is not TelegramAccountPhase.Disconnected || authorization.Revision != revision || account.Control.SourceEnabled)
            throw new TelegramAccountConflictException();
        if (!string.Equals(confirmation, account.Name, StringComparison.Ordinal))
            throw new ArgumentException("Enter the account name exactly to confirm erasure.", nameof(confirmation));
        if (db.InAccount<ArchiveErasureFile>(scope).Any())
            return;

        // Blobs have globally unique storage keys, and every blob reference uses the account's composite key.
        // Keep the keys in the same transaction that drops all their references, including interrupted transfers.
        db.Database.ExecuteSql($"""
            INSERT INTO ArchiveErasureFile (WorkspaceId, AccountId, StorageKey)
                SELECT WorkspaceId, AccountId, StorageKey FROM Blob
                WHERE WorkspaceId = {scope.WorkspaceId} AND AccountId = {scope.AccountId}
            """);

        db.Database.ExecuteSqlRaw("PRAGMA secure_delete = ON");
        db.Database.ExecuteSqlRaw("""
            INSERT INTO SearchDocumentIndex(SearchDocumentIndex, rank) VALUES('secure-delete', 1);
            INSERT INTO PeerNameIndex(PeerNameIndex, rank) VALUES('secure-delete', 1);
            INSERT INTO ArchivedTranscriptIndex(ArchivedTranscriptIndex, rank) VALUES('secure-delete', 1);
            """);
        db.InWorkspace<ReaderSettings>(account.WorkspaceId).Where(row => row.AccountId == account.AccountId)
            .ExecuteUpdate(row => row.SetProperty(value => value.PeerId, (PeerId?)null)
                .SetProperty(value => value.Revision, value => value.Revision + 1));
        db.InWorkspace<BrowserNotification>(account.WorkspaceId).Where(row => row.AccountId == account.AccountId).ExecuteDelete();

        // The append-only SaveChanges guard still applies to all ordinary writes. This explicit lifecycle
        // operation uses scoped statements in dependency order so the database checks every reference.
        EraseTopicEvidence(db, scope);
        var affectedSources = db.InAccount<ArchiveSourceChat>(scope);
        db.InWorkspace<NamedArchiveSource>(account.WorkspaceId)
            .Where(source => affectedSources.Any(chat => chat.OwnerId == source.OwnerId && chat.SourceId == source.Id))
            .ExecuteUpdate(row => row.SetProperty(value => value.Revision, value => value.Revision + 1));
        EraseRows<ArchiveSourceChat>(db, scope);
        EraseRows<TelegramChatGrant>(db, scope);
        EraseRows<ReaderChangeSettings>(db, scope);
        EraseRows<OwnMessageCleanupRow>(db, scope);
        EraseRows<CurrentConversation>(db, scope);
        EraseRows<SearchDocument>(db, scope);
        EraseRows<ArchivedTranscript>(db, scope);
        EraseRows<ArchivedCompressedCopy>(db, scope);
        EraseRows<MediaAcquisition>(db, scope);
        EraseRows<VerifiedChunk>(db, scope);
        EraseRows<Blob>(db, scope);
        EraseRows<JobAttempt>(db, scope);
        EraseRows<BackfillCursor>(db, scope);
        EraseRows<DetailRecoveryTarget>(db, scope);
        EraseRows<DetailRecoveryRun>(db, scope);
        EraseRows<ArchiveJob>(db, scope);
        EraseRows<MediaRevision>(db, scope);
        EraseRows<ObservationResolution>(db, scope);
        db.InAccount<CaptureInputRow>(scope).Where(row => row.RepeatedObservationId != null)
            .ExecuteUpdate(row => row.SetProperty(value => value.RepeatedObservationId, (ObservationId?)null));
        EraseRows<MessageObservationRow>(db, scope);
        EraseRows<CaptureInputRow>(db, scope);
        EraseRows<Message>(db, scope);
        EraseRows<ArchivedPollSnapshot>(db, scope);
        EraseRows<ArchivedReactionSnapshot>(db, scope);
        EraseRows<ArchivedPin>(db, scope);
        EraseRows<ArchivedForumTopic>(db, scope);
        EraseRows<ArchivedPeerProfile>(db, scope);
        EraseRows<GroupProfileChange>(db, scope);
        EraseRows<GroupProfile>(db, scope);
        EraseRows<GroupRosterState>(db, scope);
        EraseRows<ArchivedPeerPhoto>(db, scope);
        EraseRows<CoverageInterval>(db, scope);
        EraseRows<CaptureBatch>(db, scope);
        EraseRows<SourceCheckpoint>(db, scope);
        EraseRows<CaptureSelection>(db, scope);
        EraseRows<CapturePolicyRevision>(db, scope);
        EraseRows<ChatMigration>(db, scope);
        EraseRows<TelegramPeerAlias>(db, scope);
        EraseRows<TelegramChatFolderMember>(db, scope);
        EraseRows<TelegramChatFolder>(db, scope);
        EraseRows<Peer>(db, scope);

        var policy = db.InAccount<CapturePolicy>(scope).Single();
        policy.Desired = policy.Applied = new(checked(policy.Desired.Value + 1));
        account.Control.PolicyRevision = policy.Desired;
        (account.Control.HasKnownCaptureGap, account.Control.CoverageBatchId, account.Control.BatchCoverage) = (false, null, null);
        account.Control.Revision = new(checked(account.Control.Revision.Value + 1));
        account.Session.Revision = checked(revision + 1);
        Notify(db, scope, ArchiveResource.Account, affectsAllChats: true);
        Notify(db, scope, ArchiveResource.Archive, affectsAllChats: true);
        Notify(db, scope, ArchiveResource.Work, affectsAllChats: true);
        Audit(db, account.WorkspaceId, account.AccountId, new(actor), "archive-erasure-confirmed", account.Session.Revision);
    });

    public IReadOnlyList<MediaObjectKey> ReadArchiveErasureFiles(AccountArchive scope, int limit) => _database.Read(db =>
        db.InAccount<ArchiveErasureFile>(scope).OrderBy(row => row.StorageKey).Select(row => row.StorageKey).Take(limit).ToArray());

    public void CompleteArchiveErasureFiles(AccountArchive scope, IReadOnlyList<MediaObjectKey> removed) => Write(db =>
    {
        db.InAccount<ArchiveErasureFile>(scope).Where(row => removed.Contains(row.StorageKey)).ExecuteDelete();
        if (!db.InAccount<ArchiveErasureFile>(scope).Any())
            Notify(db, scope, ArchiveResource.Account, affectsAllChats: true);
    });

    private static void EraseRows<TEntity>(ArchiveDbContext db, AccountArchive scope) where TEntity : class, IAccountRow =>
        db.InAccount<TEntity>(scope).ExecuteDelete();
}
