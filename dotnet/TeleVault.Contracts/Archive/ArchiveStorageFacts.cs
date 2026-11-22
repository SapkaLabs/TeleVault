namespace TeleVault.Worker.Storage;

internal sealed record SqliteRuntime(string Version, string JournalMode, long Synchronous, bool ForeignKeys, bool Fts5,
    IReadOnlyList<string> CompileOptions);

internal static class ArchiveStorageFacts
{
    internal const long VolumeReserve = 512L * 1024 * 1024;
    internal const int SubscriberEventLimit = 256;
}
