namespace TeleVault.Worker.Storage;

internal enum MediaProcessingKind { Transcription = 1, Compression }
internal enum MediaProcessingState { Processing = 1, Complete, NoSavings, Superseded, Canceled, Failed }

internal sealed record MediaProcessingStatus(long Revision, MediaProcessingKind Kind, MediaProcessingState State,
    DateTimeOffset ReportedAt);

internal sealed record ReaderCompressedCopy(long Revision, long InputBytes, long OutputBytes, long VerifiedAt, string Source)
{
    internal const string Provenance = "Synthetic worker (gzip)";
    internal const int MaximumInputBytes = 1024 * 1024;
    public long SavedBytes => InputBytes - OutputBytes;
}
