using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal interface IArchiveDatabase : IDisposable
{
    string Folder { get; }
    T Read<T>(Func<ArchiveDbContext, T> operation);
    T Write<T>(Func<ArchiveDbContext, T> operation, Action<T>? committed = null);
    SqliteRuntime ReadRuntime();
    ReaderSearchResult Search(ArchiveDbContext db, AccountArchive scope, ReaderSearchQuery query,
        string[] terms);
    void RebuildSearch(ArchiveDbContext db);
}
