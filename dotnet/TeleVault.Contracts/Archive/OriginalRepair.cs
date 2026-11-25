namespace TeleVault.Worker.Storage;

internal enum OriginalCheckState { Verified, MissingObject, VolumeUnavailable, IntegrityFailed, Changed, Unreadable }
internal sealed record VerifiedDisplayMetadata(int? Width, int? Height, OriginalPreviewType? Preview);
internal sealed record OriginalCheckResult(OriginalCheckState State, long? Length = null, int? Width = null,
    int? Height = null, string? Preview = null);
