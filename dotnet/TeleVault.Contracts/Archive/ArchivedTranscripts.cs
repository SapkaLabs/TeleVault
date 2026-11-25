using System.Text;

namespace TeleVault.Worker.Storage;

internal enum TranscriptState { Processing, Available, Unavailable }

internal sealed record TranscriptResult(TranscriptState State, string Source, string? Text = null, string? Language = null)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(State) || string.IsNullOrWhiteSpace(Source) || Source.Length > 120 || Source.Any(char.IsControl) ||
            (State == TranscriptState.Available) != (Text is not null) ||
            Text is not null && (string.IsNullOrWhiteSpace(Text) || Encoding.UTF8.GetByteCount(Text) > 64 * 1024) ||
            Language is { } language && (language.Length is 0 or > 35 || language.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new ArgumentException("Invalid retained transcript result.");
    }
}

internal sealed record ReaderTranscriptSummary(long Id, TranscriptState State, string Source, long ObservedAt, string? Language);
internal sealed record ReaderTranscriptRevision(ReaderTranscriptSummary Summary, string? Text);
internal sealed record ReaderTranscriptPage(ReaderMedia Recording, IReadOnlyList<ReaderTranscriptRevision> Revisions, long? Next);
internal sealed record ReaderTranscriptHit(long Key, ReaderAnchor Anchor, long Recording, string ChatName,
    string Excerpt, string Source, long ObservedAt, int? Topic = null);
