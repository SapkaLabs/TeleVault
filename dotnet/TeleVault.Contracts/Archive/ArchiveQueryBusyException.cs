namespace TeleVault.Worker.Storage;

internal sealed class ArchiveQueryBusyException : Exception
{
    internal ArchiveQueryBusyException() : base("All Viewer read snapshots are in use.") { }
}
