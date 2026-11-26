using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public OwnMessagePreviewTarget ReadOwnMessagePreviewTarget(AccountArchive scope, long chat)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        return _database.Read(db =>
        {
            var id = new PeerId(chat);
            var peer = db.InAccount<Peer>(scope).SingleOrDefault(row => row.Id == id) ?? throw MissingTarget();
            return new OwnMessagePreviewTarget(chat, peer.Name, new(peer.Kind, peer.SourceId.Value), peer.TelegramBroadcast == true);
        });
    }

    public IReadOnlyDictionary<int, IReadOnlyList<OwnMessageBackup>> ReadOwnMessageBackups(
        AccountArchive scope, long chat, IReadOnlyList<OwnMessageCandidate> candidates) => _database.Read(db =>
    {
        var peer = new PeerId(chat);
        var backups = new Dictionary<int, IReadOnlyList<OwnMessageBackup>>();
        foreach (var batch in candidates.Chunk(100))
        {
            var byId = batch.ToDictionary(candidate => candidate.Id);
            var ids = batch.Select(candidate => new SourceMessageId(candidate.Id)).ToArray();
            var observations = (from message in db.InAccount<Message>(scope)
                                join observation in db.InAccount<MessageObservationRow>(scope) on message.Id equals observation.MessageId
                                where message.PeerId == peer && ids.Contains(message.SourceId) && !observation.Deleted &&
                                    observation.Disposition != ObservationDisposition.Unresolved
                                select new { message.SourceId, observation.Id, observation.SourceIdentity }).ToArray();
            var matching = observations.Where(row =>
                row.SourceIdentity.AsSpan().SequenceEqual(byId[(int)row.SourceId.Value].Fingerprint)).ToArray();
            var observationIds = matching.Select(row => row.Id).ToArray();
            var originals = db.InAccount<MediaRevision>(scope)
                .Where(media => observationIds.Contains(media.ObservationId) && media.Length != null &&
                    media.Acquisition != null && !media.Acquisition.Damaged && media.Acquisition.Phase == MediaRecoveryPhase.Available)
                .Select(media => new { media.ObservationId, media.Position, media.Acquisition!.Blob.StorageKey, Length = media.Length!.Value })
                .ToLookup(media => media.ObservationId, media => new OwnMessageOriginal(media.Position, media.StorageKey, media.Length));
            foreach (var group in observations.GroupBy(row => (int)row.SourceId.Value))
                backups.Add(group.Key, group.Select(row => new OwnMessageBackup(row.SourceIdentity,
                    originals[row.Id].ToArray())).ToArray());
        }
        return backups;
    });
}
