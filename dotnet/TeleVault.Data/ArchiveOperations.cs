using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations(IArchiveDatabase database, ArchiveIdentity identity, TimeProvider? captureClock = null) : IArchiveMetadata
{
    private readonly IArchiveDatabase _database = database;

    public ArchiveIdentity Identity => identity;
    public SqliteRuntime ReadRuntime() => _database.ReadRuntime();
    public void Dispose() => _database.Dispose();
    public bool IsMediaStoreInitialized() => _database.Read(db => db.Set<ArchiveStore>().Single().MediaInitialized);
    public void MarkMediaStoreInitialized() => Write(db => db.Set<ArchiveStore>().Single().MediaInitialized = true);

    private void Write(Action<ArchiveDbContext> operation) =>
        _database.Write(db => { operation(db); return true; });

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private long CaptureTime => (captureClock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
    private static WorkspaceId WorkspaceKey(long workspace)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspace);
        return new(workspace);
    }

    private static AccountArchive Scope(IAccountRow row) => new(row.WorkspaceId.Value, row.AccountId.Value);
    private static KeyNotFoundException MissingTarget() => new("The requested archive target was not found.");

    // Preserve the ASCII case-insensitive catalog and reader ordering used by the shipped reader.
    private static string SortName(string text) => string.Create(text.Length, text, static (buffer, input) =>
    {
        for (int i = 0; i < input.Length; i++)
            buffer[i] = char.IsAsciiLetterUpper(input[i]) ? char.ToLowerInvariant(input[i]) : input[i];
    });
}
