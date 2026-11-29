using System.Buffers;
using System.IO.Compression;
using System.Text;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OfflineChatZip : IDisposable
{
    private readonly int _pageSize;
    private readonly ZipArchive _zip;
    private readonly FileStream _pageFile;
    private readonly FileStream _mediaFile;
    private readonly ChatExportSelection _selection;
    private readonly OriginalOperations _originals;
    private readonly Principal _grant;
    private readonly AccountArchive _scope;
    private readonly CancellationToken _cancellation;
    private readonly TimeZoneInfo _zone;
    private readonly Dictionary<ReaderAnchor, int> _pages = [];
    private StreamWriter? _page;
    private ChatExportHeader? _header;
    private int _written;

    internal OfflineChatZip(ZipArchive zip, FileStream pageFile, FileStream mediaFile, ChatExportSelection selection,
        OriginalOperations originals, Principal grant, AccountArchive scope, CancellationToken cancellation, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        _zip = zip;
        _pageFile = pageFile;
        _mediaFile = mediaFile;
        _selection = selection;
        _originals = originals;
        _grant = grant;
        _scope = scope;
        _cancellation = cancellation;
        _zone = selection.Validate();
        _pageSize = pageSize;
    }

    internal void WriteIndex(ChatExportHeader header)
    {
        _header = header;
        using var writer = new StreamWriter(_zip.CreateEntry("index.html").Open(), Encoding.UTF8);
        var html = new OfflineChatMarkup(writer, _zone);
        html.Begin(header.ChatName);
        html.Paragraph($"{header.AccountName} · {header.MessageCount} archived messages");
        html.Paragraph($"Snapshot {html.Time(header.SnapshotAt.ToUnixTimeSeconds())} · Archive commit {header.Commit}");
        html.Paragraph($"Inclusive dates {header.From?.ToString("yyyy-MM-dd") ?? "open"} to {header.Through?.ToString("yyyy-MM-dd") ?? "open"} ({header.Zone})");
        if (header.MessageCount == 0)
            html.Paragraph("No archived messages match this range.");
        else
        {
            writer.Write("<ol>");
            for (int page = 1; page <= PageCount; page++)
            {
                writer.Write("<li>");
                html.Link(PagePath(page), $"Messages {(page - 1) * _pageSize + 1}–{Math.Min(page * _pageSize, header.MessageCount)}");
                writer.Write("</li>");
            }
            writer.Write("</ol>");
        }
        html.End();
    }

    internal void PlanLinks(IReadOnlyList<ReaderAnchor> anchors)
    {
        for (int index = 0; index < anchors.Count; index++)
            _pages.Add(anchors[index], index / _pageSize + 1);
    }

    internal void WriteMessage(ChatExportMessage item)
    {
        _cancellation.ThrowIfCancellationRequested();
        ChatExportWriter.Authorize(_grant, _scope);
        if (_written % _pageSize == 0)
        {
            FinishPage();
            _page = new StreamWriter(_pageFile, Encoding.UTF8, 8192, leaveOpen: true);
            var opening = new OfflineChatMarkup(_page, _zone);
            opening.Begin(_header!.ChatName);
            WriteNavigation(opening, _written / _pageSize + 1);
        }

        var html = new OfflineChatMarkup(_page!, _zone);
        var anchor = item.Message.Anchor;
        html.BeginMessage(anchor, item.Message, ++_written);
        foreach (var revision in item.Revisions)
        {
            _cancellation.ThrowIfCancellationRequested();
            html.BeginObservation(revision.Observation, revision.Observation.Id == item.Message.CurrentObservation);
            if (revision.Observation.ReplyTo is not null)
            {
                html.Reply(revision.ReplyTarget is { } original && _pages.TryGetValue(original, out int page)
                    ? PagePath(page) + "#" + OfflineChatMarkup.MessageId(original) : null);
                if (revision.Observation.ReplyQuote is { } quote)
                {
                    html.Paragraph("Captured quote");
                    html.RichText(quote.Text, quote.Entities);
                }
            }
            html.RichText(revision.Observation.Text, revision.Observation.Entities);
            if (revision.Observation.Detail is { } detail)
                html.MessageDetail(detail);
            if (revision.RecoveredDetail is { } recovered)
            {
                html.Paragraph($"Details recovered {html.Time(recovered.ObservedAt)}");
                html.MessageDetail(recovered.Detail);
            }
            foreach (var recording in revision.Media)
            {
                var media = IncludeMedia(recording);
                html.Recording(recording.Media, media.Path, media.Mime, media.Reason, _selection.EmbedPlayback);
                foreach (var transcript in recording.Transcripts)
                    html.Transcript(transcript);
            }
            html.EndObservation();
        }
        foreach (var reaction in item.Reactions)
            html.Reactions(reaction);
        foreach (var poll in item.Polls)
        {
            html.Paragraph($"Poll results observed {html.Time(poll.ObservedAt)}");
            html.MessageDetail(poll.Detail);
        }
        html.EndMessage();
    }

    private (string? Path, string? Mime, string? Reason) IncludeMedia(ChatExportRecording recording)
    {
        _cancellation.ThrowIfCancellationRequested();
        var media = recording.Media;
        if (_selection.Media is { } categories && !categories.Contains(Category(media)))
            return (null, null, "Media category excluded");
        if (media.State != ReaderMediaAvailability.Available)
            return (null, null, Availability(media));
        var original = recording.ReadOriginal?.Invoke();
        if (original is null)
            return (null, null, "Verified archive copy is missing");
        if (_selection.MaxFileBytes is { } limit && original.Metadata.Length > limit)
            return (null, null, "Exceeds the selected per-file size limit");

        _mediaFile.SetLength(0);
        _mediaFile.Position = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            // Verify a complete copy before creating a ZIP entry, so a missing block leaves no partial member.
            using var source = _originals.OpenForExport(_grant, _scope, new(media.Id), original);
            for (long offset = 0; offset < original.Metadata.Length;)
            {
                _cancellation.ThrowIfCancellationRequested();
                var block = source.ReadBlock(_grant, offset, buffer);
                _mediaFile.Write(buffer.AsSpan(0, block.Length));
                offset += block.Length;
            }
        }
        catch (OriginalIntegrityException error)
        {
            return (null, null, error.Fault switch
            {
                ArchiveJobCondition.OriginalMissing => "Original is missing from the archive volume",
                ArchiveJobCondition.StorageMissing => "Archive volume is unavailable",
                _ => "Archive copy failed verification",
            });
        }
        catch (FileNotFoundException)
        {
            return (null, null, "Original is missing from the archive volume");
        }
        catch (Exception error) when (error is DirectoryNotFoundException or DriveNotFoundException)
        {
            return (null, null, "Archive volume is unavailable");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }

        var preview = original.Metadata.Preview;
        string path = FormattableString.Invariant($"media/{media.Id}.{Extension(preview)}");
        _mediaFile.Position = 0;
        using var entry = _zip.CreateEntry(path, CompressionLevel.Fastest).Open();
        Copy(_mediaFile, entry);
        return (path, preview?.Mime(), null);
    }

    internal void FinishPage()
    {
        if (_page is null)
            return;
        int number = (_written - 1) / _pageSize + 1;
        var html = new OfflineChatMarkup(_page, _zone);
        WriteNavigation(html, number);
        html.End();
        _page.Dispose();
        _page = null;
        _pageFile.Position = 0;
        using (var entry = _zip.CreateEntry(PagePath(number)).Open())
            Copy(_pageFile, entry);
        _pageFile.SetLength(0);
        _pageFile.Position = 0;
    }

    private void Copy(Stream input, Stream output)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                _cancellation.ThrowIfCancellationRequested();
                int read = input.Read(buffer.AsSpan());
                if (read == 0)
                    return;
                output.Write(buffer.AsSpan(0, read));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private void WriteNavigation(OfflineChatMarkup html, int page)
    {
        html.BeginNavigation();
        html.Link("index.html", "Index");
        if (page > 1)
            html.Link(PagePath(page - 1), "Previous page");
        if (page < PageCount)
            html.Link(PagePath(page + 1), "Next page");
        html.EndNavigation();
    }

    private int PageCount => (_header!.MessageCount + _pageSize - 1) / _pageSize;
    private static string PagePath(int page) => FormattableString.Invariant($"page-{page:D4}.html");
    private static string Extension(OriginalPreviewType? preview) => preview switch
    {
        OriginalPreviewType.Jpeg => "jpg", OriginalPreviewType.Png => "png", OriginalPreviewType.Gif => "gif", OriginalPreviewType.Webp => "webp",
        OriginalPreviewType.Mp4 => "mp4", OriginalPreviewType.Webm => "webm",
        OriginalPreviewType.Ogg => "ogg", OriginalPreviewType.Wav => "wav", OriginalPreviewType.Mp3 => "mp3", OriginalPreviewType.M4a => "m4a",
        _ => "bin",
    };
    private static ChatExportMediaCategory Category(ReaderMedia media) => media.Kind switch
    {
        ArchivedMediaKind.Photo or ArchivedMediaKind.Animation or ArchivedMediaKind.Sticker => ChatExportMediaCategory.Images,
        ArchivedMediaKind.Video or ArchivedMediaKind.RoundVideo => ChatExportMediaCategory.Video,
        ArchivedMediaKind.Voice or ArchivedMediaKind.Audio => ChatExportMediaCategory.Audio,
        _ when media.Preview?.StartsWith("image/", StringComparison.Ordinal) == true => ChatExportMediaCategory.Images,
        _ when media.Preview?.StartsWith("video/", StringComparison.Ordinal) == true => ChatExportMediaCategory.Video,
        _ when media.Preview?.StartsWith("audio/", StringComparison.Ordinal) == true => ChatExportMediaCategory.Audio,
        _ => ChatExportMediaCategory.Files,
    };
    private static string Availability(ReaderMedia media) => media.Condition switch
    {
        ArchiveJobCondition.HistoricalBytes => "Earlier bytes are unavailable",
        ArchiveJobCondition.WaitingForChatAccess => "Waiting for chat access",
        ArchiveJobCondition.SourceRevisionUnavailable => "This attachment revision is unavailable from Telegram",
        ArchiveJobCondition.AutomaticRetriesStopped => "Automatic retries stopped",
        ArchiveJobCondition.LegacyMediaReasonUnknown => "Original unavailable. The reason is unknown.",
        ArchiveJobCondition.SourceSizeLimit => "Exceeds the Telegram web-file size limit",
        ArchiveJobCondition.StorageMissing => "Archive volume is unavailable",
        ArchiveJobCondition.IntegrityRepair => "Archive copy needs integrity repair",
        ArchiveJobCondition.OriginalMissing => "Original is missing from the archive volume",
        _ => media.State switch
        {
            ReaderMediaAvailability.Pending => "Download pending at the snapshot",
            ReaderMediaAvailability.Downloading => "Download still in progress at the snapshot",
            ReaderMediaAvailability.Paused => "Download paused",
            ReaderMediaAvailability.Waiting => "Download waiting for a condition",
            ReaderMediaAvailability.Filtered => "Downloads excluded by chat selection",
            ReaderMediaAvailability.RetryScheduled => "Download retry scheduled",
            ReaderMediaAvailability.Failed => "Download failed",
            ReaderMediaAvailability.Repair => "Archive copy needs repair",
            _ => "Original bytes were not captured",
        },
    };

    public void Dispose() => _page?.Dispose();
}
