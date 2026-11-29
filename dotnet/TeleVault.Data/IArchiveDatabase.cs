using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal interface IArchiveDatabase : IDisposable
{
    T Read<T>(Func<ArchiveDbContext, T> operation);
    long CommitRevision { get; }
    long DownloadCommitRevision { get; }
    T ReadViewer<T>(Func<ArchiveDbContext, T> operation, CancellationToken cancellation);
    T ReadSnapshot<T>(Func<ArchiveDbContext, T> operation);
    T Write<T>(Func<ArchiveDbContext, T> operation, Action<T>? committed = null);
    SqliteRuntime ReadRuntime();
    IOriginalDigestTally OpenOriginalDigestTally();
    IReadOnlyList<OriginalDuplicateGroup> ReadOriginalDuplicateGroups(ArchiveDbContext db, AccountArchive scope,
        OriginalDuplicateGroup? after, int limit);
    void RestorePrunedOriginalRepairJobs(ArchiveDbContext db, AccountArchive scope, BlobId blob, ArchiveJobCondition condition);
    void AddOriginalRepairNotificationChats(ArchiveDbContext db, AccountArchive scope, BlobId blob, long notification);
    ReaderSearchResult Search(ArchiveDbContext db, AccountArchive scope, ReaderSearchQuery query,
        string[] terms, long? selectedChatsUser);
    ReaderChangeResults ReadChangeRows(ArchiveDbContext db, AccountArchive scope, long? chat, ReaderChangeKind kind,
        long? since, ReaderChangeCursor? before, long? seen, long? selectedChatsUser);
    void RebuildSearch(ArchiveDbContext db);
}
