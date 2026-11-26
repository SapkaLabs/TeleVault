using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

/// <summary>A position in one archive, workspace and browser stream epoch.</summary>
internal sealed record ArchiveCursor(string Archive, string Epoch, long Workspace, long Sequence)
{
    internal bool IsWellFormed => Workspace > 0 && Sequence >= 0 && IsIdentifier(Archive) && IsIdentifier(Epoch);

    private static bool IsIdentifier(string value) => value.Length == 32 &&
        value.All(character => char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');
}

internal enum ArchiveResource { Archive = 1, Account = 2, Work = 3 }

/// <summary>A committed resource invalidation. Content is read through the authorized archive endpoints.</summary>
internal sealed record ArchiveNotification(int Version, ArchiveCursor Cursor, long? Account, ArchiveResource Resource);

internal enum ReplayRejection { Malformed, Foreign, Expired, Future, SlowReader }

internal abstract record ArchiveReplay
{
    internal sealed record Available(ImmutableArray<ArchiveNotification> Events, ArchiveCursor Through) : ArchiveReplay;
    internal sealed record Rejected(ReplayRejection Reason) : ArchiveReplay;
}
