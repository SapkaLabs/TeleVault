using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal interface IArchiveDatabase : IDisposable
{
    T Read<T>(Func<ArchiveDbContext, T> operation);
    T ReadSnapshot<T>(Func<ArchiveDbContext, T> operation);
    T Write<T>(Func<ArchiveDbContext, T> operation, Action<T>? committed = null);
    SqliteRuntime ReadRuntime();
    ReaderSearchResult Search(ArchiveDbContext db, AccountArchive scope, ReaderSearchQuery query,
        string[] terms);
    ReaderChangeResults ReadChangeRows(ArchiveDbContext db, AccountArchive scope, long? chat, ReaderChangeKind kind,
        long? since, ReaderChangeCursor? before, long? seen);
    void RebuildSearch(ArchiveDbContext db);
}
