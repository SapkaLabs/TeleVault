using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public long? FirstExportDate(AccountArchive scope, long chat) => _database.Read(db =>
    {
        RequireChat(db, scope, chat);
        return Conversation(db, ReadRoute(db, scope, chat)).Min(row => row.SentAt);
    });

    public void VisitChatExport(AccountArchive scope, long chat, ChatExportSelection selection, int maximum,
        Action<ChatExportHeader> header, Action<ChatExportMessage> message, CancellationToken cancellation,
        Action<IReadOnlyList<ReaderAnchor>>? anchors = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        var zone = selection.Validate();
        long? start = selection.From is { } from ? DayStart(from, zone) : null;
        long? end = selection.Through is { } through ? DayStart(through.AddDays(1), zone) : null;
        _database.ReadSnapshot(db =>
        {
            cancellation.ThrowIfCancellationRequested();
            // The first durable read fixes the WAL view for the entire export, including mutable availability.
            long commit = db.Set<ArchiveStore>().Select(store => store.LastId).Single();
            var sampledAt = DateTimeOffset.FromUnixTimeSeconds(CaptureTime);
            var summary = RequireChat(db, scope, chat);
            var route = ReadRoute(db, scope, chat);
            var conversation = Conversation(db, route);
            if (start.HasValue)
                conversation = conversation.Where(row => row.SentAt >= start);
            if (end.HasValue)
                conversation = conversation.Where(row => row.SentAt < end);
            int count = conversation.Select(row => row.MessageId).Take(checked(maximum + 1)).Count();
            if (count > maximum)
                throw new ChatExportLimitException(
                    $"An export can include up to {maximum.ToString("N0", CultureInfo.InvariantCulture)} messages. Narrow the date range.");
            header(new(scope.AccountId, chat, summary.Name, summary.AccountName, sampledAt, commit, count,
                selection.From, selection.Through, selection.Zone));
            if (anchors is not null)
                anchors(conversation.OrderBy(row => row.PeerId != route.First).ThenBy(row => row.SourceId)
                    .Select(row => new { row.PeerId, row.SourceId }).AsEnumerable()
                    .Select(row => new ReaderAnchor(row.PeerId.Value, row.SourceId.Value)).ToArray());

            var exportPeers = selection.Format == ChatExportFormat.HtmlZip
                ? db.InAccount<Peer>(scope).Where(peer => peer.Id == route.Chat || peer.Id == route.Other)
                    .Select(peer => new { peer.Kind, peer.SourceId, peer.Id }).AsEnumerable()
                    .ToDictionary(peer => (peer.Kind, peer.SourceId), peer => peer.Id)
                : null;
            var versions = db.InAccount<MessageObservationRow>(scope);
            TimelineKey? cursor = null;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var candidates = cursor is null ? conversation : Bound(conversation, route, cursor, older: false);
                var batch = candidates.OrderBy(row => row.PeerId != route.First).ThenBy(row => row.SourceId)
                    .Take(32).Select(row => new
                    {
                        row.MessageId, row.PeerId, row.SourceId, row.SentAt, row.ObservationId, row.Observation.Deleted,
                        Modified = row.Observation.Batch.ObservedAt,
                        Created = versions.Where(version => version.MessageId == row.MessageId).OrderBy(version => version.Id)
                            .Select(version => version.Batch.ObservedAt).First(),
                        HasPoll = versions.Any(version => version.MessageId == row.MessageId && version.PollId != null),
                    }).ToArray();
                if (batch.Length == 0)
                    break;
                foreach (var row in batch)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var anchor = new ReaderAnchor(row.PeerId.Value, row.SourceId.Value);
                    message(new(new(anchor, row.ObservationId.Value, row.SentAt, row.Created, row.Modified, row.Deleted),
                        ExportRevisions(db, scope, row.MessageId, anchor, exportPeers, cancellation),
                        ExportReactions(db, scope, row.PeerId, row.SourceId, cancellation),
                        row.HasPoll ? ExportPolls(db, scope, row.MessageId, cancellation) : []));
                }
                if (batch.Length < 32)
                    break;
                cursor = new(batch[^1].PeerId, batch[^1].SourceId);
            }
            return true;
        });
    }

    private static IEnumerable<ChatExportRevision> ExportRevisions(ArchiveDbContext db, AccountArchive scope, MessageId message,
        ReaderAnchor anchor, IReadOnlyDictionary<(TelegramPeerKind Kind, SourcePeerId Source), PeerId>? exportPeers, CancellationToken cancellation)
    {
        var history = db.InAccount<MessageObservationRow>(scope).Where(row => row.MessageId == message);
        var resolutions = db.InAccount<ObservationResolution>(scope);
        var recovered = RecoveredDetails(db, scope);
        var after = new ObservationId(0);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var rows = history.Where(row => row.Id > after).OrderBy(row => row.Id).Take(16)
                .Select(row => new
                {
                    row.Id, row.Body, row.SentAt, row.EditedAt, row.Deleted, row.SenderDisplay, row.Outgoing, row.ReplyTo, row.Album,
                    row.ReplyPeerKind, row.ReplyPeer, row.ReplyQuote,
                    row.Forwarded, row.ForwardKind, row.ForwardPeer, row.ForwardPost, row.TextEntities, row.Detail,
                    row.Batch.ObservedAt, row.Batch.Origin,
                    Supplement = recovered.Where(candidate => candidate.ObservationId == row.Id).OrderByDescending(candidate => candidate.JobId)
                        .Select(candidate => candidate.Detail).FirstOrDefault(),
                    SupplementAt = recovered.Where(candidate => candidate.ObservationId == row.Id).OrderByDescending(candidate => candidate.JobId)
                        .Select(candidate => candidate.CheckedAt).FirstOrDefault(),
                    Resolution = resolutions.Where(candidate => candidate.ObservationId == row.Id).OrderByDescending(candidate => candidate.Id)
                        .Select(candidate => (ObservationDisposition?)candidate.Disposition).FirstOrDefault() ?? row.Disposition,
                }).ToArray();
            if (rows.Length == 0)
                yield break;
            var media = ReaderMediaFor(db, scope, rows.Select(row => row.Id).ToArray(), includeAll: true);
            foreach (var row in rows)
            {
                cancellation.ThrowIfCancellationRequested();
                var resolution = row.Resolution switch
                {
                    ObservationDisposition.Historical => ReaderResolution.Historical,
                    ObservationDisposition.Unresolved => ReaderResolution.Unresolved,
                    _ => ReaderResolution.Confirmed,
                };
                ReaderAnchor? reply = null;
                if (exportPeers is not null && row.ReplyTo is { } replied)
                {
                    if (row.ReplyPeer is not { } source)
                        reply = new(anchor.Chat, replied.Value);
                    else if (row.ReplyPeerKind is { } kind && exportPeers.TryGetValue((kind, source), out var peer))
                        reply = new(peer.Value, replied.Value);
                }
                yield return new(new(row.Id.Value, row.ObservedAt, row.Origin, resolution, row.Body, row.SentAt, row.EditedAt,
                    row.Deleted, row.SenderDisplay, row.Outgoing, row.ReplyTo?.Value, row.Album?.ToString(CultureInfo.InvariantCulture),
                    row.Forwarded ? new(row.ForwardKind, row.ForwardPeer?.Value, row.ForwardPost?.Value) : null,
                    ReadTextEntities(row.TextEntities), ArchivedDetailJson.Read(row.Detail),
                    row.ReplyPeerKind, row.ReplyPeer?.Value, ReadReplyQuote(row.ReplyQuote)),
                    media.GetValueOrDefault(row.Id, []).Select(item => new ChatExportRecording(item,
                        ExportTranscripts(db, scope, item, cancellation),
                        exportPeers is not null ? () => ReadExportOriginal(db, scope, new(item.Id)) : null)),
                    row.SupplementAt is { } recoveredAt && ArchivedDetailJson.Read(row.Supplement) is { } detail
                        ? new(recoveredAt, detail) : null, reply);
            }
            if (rows.Length < 16)
                yield break;
            after = rows[^1].Id;
        }
    }

    private static ChatExportOriginal? ReadExportOriginal(ArchiveDbContext db, AccountArchive scope, MediaRevisionId recording) =>
        ReadReaderOriginal(db, scope, recording) is { } original
            ? new(original, offset => ReadReaderOriginalChunk(db, scope, recording, original, offset)) : null;

    private static IEnumerable<ReaderTranscriptRevision> ExportTranscripts(ArchiveDbContext db, AccountArchive scope, ReaderMedia media,
        CancellationToken cancellation)
    {
        if (media.Transcript is null)
            yield break;
        var recording = new MediaRevisionId(media.Id);
        var rows = db.InAccount<ArchivedTranscript>(scope).Where(row => row.MediaId == recording).OrderBy(row => row.Id)
            .Select(row => new ReaderTranscriptRevision(new(row.Id, row.State, row.Source, row.ObservedAt, row.Language), row.Body));
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            yield return row;
        }
    }

    private static IEnumerable<ReaderReactionSnapshot> ExportReactions(ArchiveDbContext db, AccountArchive scope, PeerId peer,
        SourceMessageId message, CancellationToken cancellation)
    {
        var rows = db.InAccount<ArchivedReactionSnapshot>(scope).Where(row => row.PeerId == peer && row.SourceId == message)
            .OrderBy(row => row.BatchId).ThenBy(row => row.Ordinal)
            .Select(row => new { row.BatchId, row.Ordinal, row.Batch.ObservedAt, row.Batch.Origin, row.Counts, row.Earlier });
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            yield return new(new(row.BatchId.Value, row.Ordinal), row.ObservedAt, row.Origin,
                ArchiveReactionSet.FromArchiveJson(row.Counts), row.Earlier);
        }
    }

    private static IEnumerable<ReaderPollObservation> ExportPolls(ArchiveDbContext db, AccountArchive scope,
        MessageId message, CancellationToken cancellation)
    {
        var ids = db.InAccount<MessageObservationRow>(scope).Where(row => row.MessageId == message && row.PollId != null)
            .Select(row => row.PollId!.Value);
        var rows = db.InAccount<ArchivedPollSnapshot>(scope).Where(row => ids.Contains(row.PollId))
            .OrderBy(row => row.BatchId).ThenBy(row => row.Ordinal)
            .Select(row => new { row.BatchId, row.Ordinal, row.Batch.ObservedAt, row.Detail });
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            if (ArchivedDetailJson.Read(row.Detail) is ArchivedMessageDetail.Poll poll)
                yield return new(new(row.BatchId.Value, row.Ordinal), row.ObservedAt, poll);
        }
    }
}
