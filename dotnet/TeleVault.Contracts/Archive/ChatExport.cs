using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

internal enum ChatExportFormat { Json, HtmlZip }
internal enum ChatExportMediaCategory { Images, Video, Audio, Files }

internal sealed record ChatExportSelection([property: JsonRequired] ChatExportFormat Format, DateOnly? From, DateOnly? Through, string Zone,
    IReadOnlyList<ChatExportMediaCategory>? Media = null, long? MaxFileBytes = null, bool EmbedPlayback = true)
{
    internal TimeZoneInfo Validate()
    {
        if (!Enum.IsDefined(Format) || From > Through ||
            From is { Year: < 2 or > 9998 } || Through is { Year: < 2 or > 9998 } ||
            MaxFileBytes is <= 0 || Media is { } media && (media.Count > 4 || media.Any(item => !Enum.IsDefined(item))) ||
            string.IsNullOrEmpty(Zone) || Zone.Length > 128 || !TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out var zone))
            throw new ArgumentException("Invalid chat export dates or time zone.");
        return zone;
    }
}

internal sealed record ChatExportOptions(long? FirstSentAt, int MessageLimit, IReadOnlyList<ChatExportFormat> Formats, long? ZipByteLimit);
internal sealed record ChatExportHeader(long Account, long Chat, string ChatName, string AccountName,
    DateTimeOffset SnapshotAt, long Commit, int MessageCount, DateOnly? From, DateOnly? Through, string Zone);
internal sealed record ChatExportMessage(ExportMessageFacts Message, IEnumerable<ChatExportRevision> Revisions,
    IEnumerable<ReaderReactionSnapshot> Reactions, IEnumerable<ReaderPollObservation> Polls);
internal sealed record ExportMessageFacts(ReaderAnchor Anchor, long CurrentObservation, long? SentAt, long CreatedAt, long ModifiedAt, bool Deleted);
internal sealed record ChatExportRevision(ExportObservationFacts Observation, IEnumerable<ChatExportRecording> Media,
    ExportRecoveredDetail? RecoveredDetail = null, ReaderAnchor? ReplyTarget = null);
internal sealed record ExportRecoveredDetail(long ObservedAt, ArchivedMessageDetail Detail);
internal sealed record ExportObservationFacts(long Id, long ObservedAt, ReaderProvenance Provenance, ReaderResolution Resolution,
    string? Text, long? SentAt, long? EditedAt, bool Deleted, string? Sender, bool? Outgoing, long? ReplyTo,
    string? Album, ReaderForwardSource? Forward, IReadOnlyList<ArchivedTextEntity>? Entities, ArchivedMessageDetail? Detail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TelegramPeerKind? ReplyPeerKind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ReplyPeer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CapturedReplyQuote? ReplyQuote = null);
internal sealed record ChatExportRecording(ReaderMedia Media, IEnumerable<ReaderTranscriptRevision> Transcripts,
    Func<ChatExportOriginal?>? ReadOriginal = null);
internal sealed record ChatExportOriginal(ReaderOriginal Metadata, Func<long, MediaChunk> ReadChunk);
internal sealed class ChatExportLimitException(string message) : InvalidOperationException(message);
internal sealed record ChatExportReceipt(Guid Id, string FileName, long Length, ChatExportFormat Format = ChatExportFormat.Json);
