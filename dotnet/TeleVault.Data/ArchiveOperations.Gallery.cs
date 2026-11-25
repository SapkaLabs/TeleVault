using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderSharedMedia ReadSharedMedia(AccountArchive scope, long chat, long? after, ReaderMediaCategory? category, string? filter, int? topic,
        long? applicationUser = null)
    {
        const int pageSize = 50;
        string search = filter?.Trim().ToLowerInvariant() ?? "";
        if (after is <= 0 || (category is { } value && !Enum.IsDefined(value)) ||
            search.Length > 128 || (search.Length > 0 && category != ReaderMediaCategory.Audio))
            throw new ArgumentException("Invalid shared media request.");

        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var route = ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser));
            var conversation = InTopic(Conversation(db, route), chat, ResolveTopic(db, scope, chat, topic));
            var forums = ReaderForums(db, scope);
            var documents = db.InAccount<SearchDocument>(scope);
            var retained = from row in conversation
                           join document in documents on row.MessageId equals document.MessageId
                           join item in ReaderAttachments(db, scope) on document.ObservationId equals item.ObservationId
                           select new
                           {
                               row.PeerId, row.SourceId, row.SentAt, item.Id, item.ObservationId, item.FileName,
                               Topic = row.TopicId ?? (forums.Any(forum => forum.Id == row.PeerId) ? CapturedForumTopic.GeneralId : (int?)null),
                               Category = item.DisplayKind == ArchivedMediaKind.Voice || item.DisplayKind == ArchivedMediaKind.Audio ||
                                   item.DisplayKind == null && item.Mime != null && item.Mime.StartsWith("audio/")
                                   ? ReaderMediaCategory.Audio
                                   : item.DisplayKind == ArchivedMediaKind.Photo || item.DisplayKind == ArchivedMediaKind.Video ||
                                     item.DisplayKind == ArchivedMediaKind.Animation || item.DisplayKind == ArchivedMediaKind.RoundVideo ||
                                     item.DisplayKind == null && item.Kind == CapturedMediaKind.Photo
                                       ? ReaderMediaCategory.Visual : ReaderMediaCategory.Files,
                               DeletedAt = row.Observation.Deleted ? (long?)row.Observation.Batch.ObservedAt : null,
                               Sender = item.Observation.SenderDisplay,
                               Caption = item.Observation.Body,
                               Entities = item.Observation.TextEntities,
                           };
            var categories = retained.Select(item => item.Category).Distinct().OrderBy(value => value).ToArray();
            ReaderMediaCategory? selected = category ?? (categories.Length > 0 ? categories[0] : null);
            if (selected is null || !categories.Contains(selected.Value))
                return new ReaderSharedMedia(categories, selected, [], null);

            var query = retained.Where(item => item.Category == selected.Value);
            if (after is { } boundary)
            {
                var id = new MediaRevisionId(boundary);
                query = query.Where(item => item.Id < id);
            }
            if (search.Length > 0)
            {
                var transcripts = db.InAccount<ArchivedTranscript>(scope);
                query = query.Where(item => item.FileName != null && item.FileName.ToLower().Contains(search) ||
                    transcripts.Where(row => row.MediaId == item.Id).OrderByDescending(row => row.Id)
                        .Select(row => row.State == TranscriptState.Available && row.Body != null && row.Body.ToLower().Contains(search))
                        .FirstOrDefault());
            }
            var rows = query.OrderByDescending(item => item.Id).Take(pageSize + 1).ToArray();
            var page = rows.Take(pageSize).ToArray();
            var attachments = ReaderMediaFor(db, scope, page.Select(row => row.ObservationId).Distinct().ToArray(),
                includeAll: true, selected: page.Select(row => row.Id).ToArray()).Values
                .SelectMany(items => items).ToDictionary(item => item.Id);
            var items = page.Select(row => new ReaderGalleryItem(new(row.PeerId.Value, row.SourceId.Value), row.Sender,
                row.SentAt, row.DeletedAt, row.Caption, ReadTextEntities(row.Entities), attachments[row.Id.Value], row.Topic)).ToArray();
            return new ReaderSharedMedia(categories, selected, items, rows.Length > pageSize ? rows[pageSize - 1].Id.Value : null);
        });
    }
}
