using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public AssistantAttachmentData ReadAssistantAttachment(AccountArchive scope, ReaderAnchor anchor, long observation,
        MediaRevisionId revision) => _database.Read(db =>
    {
        var media = InAttachment(db, scope, anchor).Where(row => row.Id == revision && row.ObservationId == new ObservationId(observation))
            .Select(row => new { row.FileName, row.Mime }).SingleOrDefault() ?? throw MissingTarget();
        var transcript = AssistantTranscripts(db, scope, revision)
            .Select(row => new ReaderTranscriptSummary(row.Id, row.State, row.Source, row.ObservedAt, row.Language)).FirstOrDefault();
        long? compressed = db.InAccount<ArchivedCompressedCopy>(scope).Where(row => row.MediaId == revision)
            .Select(row => (long?)row.OutputBytes).SingleOrDefault();
        return new AssistantAttachmentData(media.FileName, media.Mime, transcript, compressed);
    });

    public ReaderTranscriptRevision? ReadAssistantTranscript(AccountArchive scope, ReaderAnchor anchor, long observation,
        MediaRevisionId revision) => _database.Read(db =>
    {
        var attachment = InAttachment(db, scope, anchor).Where(row => row.Id == revision && row.ObservationId == new ObservationId(observation));
        return AssistantTranscripts(db, scope, revision).Where(_ => attachment.Any()).Select(row =>
                new ReaderTranscriptRevision(new(row.Id, row.State, row.Source, row.ObservedAt, row.Language), row.Body))
            .FirstOrDefault();
    });

    private static IOrderedQueryable<ArchivedTranscript> AssistantTranscripts(ArchiveDbContext db, AccountArchive scope,
        MediaRevisionId revision) => db.InAccount<ArchivedTranscript>(scope).Where(row => row.MediaId == revision)
            .OrderByDescending(row => row.State == TranscriptState.Available).ThenByDescending(row => row.Id);

    public long? TryRetainTranscript(LiveCaptureAuthority authority, MediaRevisionId revision, Guid delivery, long? expected,
        TranscriptResult result, MediaManifest? original = null)
    {
        if (delivery == Guid.Empty || expected is <= 0)
            throw new ArgumentException("Invalid transcript delivery.");
        result.Validate();
        var scope = authority.Scope;
        return _database.Write<long?>(db =>
        {
            if (!HasAuthority(db, authority) || original is not null && !HasProcessingOriginal(db, scope, revision, original))
                return null;
            var file = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision)
                .Select(row => new { row.DisplayKind, row.Mime, row.Observation.Message.PeerId }).SingleOrDefault();
            if (file is null || !SupportsTranscript(file.DisplayKind, file.Mime) ||
                !db.InAccount<Peer>(scope).Any(row => row.Id == file.PeerId && row.Selected))
                return null;

            var history = db.InAccount<ArchivedTranscript>(scope).Where(row => row.MediaId == revision);
            var repeated = history.Where(row => row.Delivery == delivery)
                .Select(row => new { row.Id, row.State, row.Source, row.Body, row.Language }).SingleOrDefault();
            if (repeated is not null)
                return repeated.State == result.State && repeated.Source == result.Source && repeated.Body == result.Text &&
                    repeated.Language == result.Language ? repeated.Id : null;
            if (history.OrderByDescending(row => row.Id).Select(row => (long?)row.Id).FirstOrDefault() != expected)
                return null;

            long id = db.AllocateId();
            db.Add(new ArchivedTranscript
            {
                WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), Id = id, MediaId = revision, Delivery = delivery,
                State = result.State, Source = result.Source, Body = result.Text, Language = result.Language, ObservedAt = CaptureTime,
            });
            Notify(db, scope, ArchiveResource.Archive, [file.PeerId]);
            return id;
        });
    }

    public ReaderTranscriptPage ReadTranscript(AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision, long? after)
    {
        const int size = 8;
        if (anchor.Message <= 0 || after is <= 0)
            throw new ArgumentException("Invalid transcript history position.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, anchor.Chat);
            var peer = new PeerId(anchor.Chat);
            var source = new SourceMessageId(anchor.Message);
            var media = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision &&
                row.Observation.Message.PeerId == peer && row.Observation.Message.SourceId == source)
                .Select(row => new { row.ObservationId, row.Mime, row.DisplayKind }).SingleOrDefault();
            if (media is null || !SupportsTranscript(media.DisplayKind, media.Mime))
                throw MissingTarget();

            var recording = ReaderMediaFor(db, scope, [media.ObservationId], only: revision)
                .GetValueOrDefault(media.ObservationId)?.SingleOrDefault() ?? throw MissingTarget();
            var history = db.InAccount<ArchivedTranscript>(scope).Where(row => row.MediaId == revision);
            if (after is { } cursor)
                history = history.Where(row => row.Id < cursor);
            var rows = history.OrderByDescending(row => row.Id).Take(size + 1)
                .Select(row => new ReaderTranscriptRevision(new(row.Id, row.State, row.Source, row.ObservedAt, row.Language), row.Body))
                .ToArray();
            return new ReaderTranscriptPage(recording, rows.Take(size).ToArray(), rows.Length > size ? rows[size - 1].Summary.Id : null);
        });
    }

    private static Dictionary<MediaRevisionId, ReaderTranscriptSummary> ReadTranscriptHeads(ArchiveDbContext db, AccountArchive scope,
        MediaRevisionId[] media)
    {
        if (media.Length == 0)
            return [];
        return db.InAccount<ArchivedTranscript>(scope).Where(row => media.Contains(row.MediaId))
            .Select(row => new { row.MediaId, row.Id, row.State, row.Source, row.ObservedAt, row.Language })
            .GroupBy(row => row.MediaId).Select(group => group.OrderByDescending(row => row.Id).First())
            .AsEnumerable().ToDictionary(row => row.MediaId,
                row => new ReaderTranscriptSummary(row.Id, row.State, row.Source, row.ObservedAt, row.Language));
    }

    private static bool SupportsTranscript(ArchivedMediaKind? kind, string? mime) =>
        kind is ArchivedMediaKind.Audio or ArchivedMediaKind.Voice or ArchivedMediaKind.Video or ArchivedMediaKind.RoundVideo ||
        kind is null && mime is not null && (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
            mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase));
}
