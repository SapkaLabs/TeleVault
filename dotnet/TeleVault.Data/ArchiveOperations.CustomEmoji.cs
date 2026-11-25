using System.Collections.Immutable;
using System.Globalization;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private sealed class EmojiCapture(ArchiveDbContext db, HashSet<SourceMediaId> saved, Dictionary<ObservationId, int> positions)
    {
        private const int FirstPosition = 4096;
        internal static EmojiCapture? Start(ArchiveDbContext db, AccountArchive scope, ImmutableArray<CaptureInput> inputs,
            IEnumerable<ObservationId?> current)
        {
            var requested = inputs.SelectMany(input => References(input)).Select(item => new SourceMediaId(item.Document)).Distinct().ToArray();
            if (requested.Length == 0)
                return null;
            var selected = db.InAccount<Peer>(scope).Where(row => row.Selected);
            var previous = EmojiDocuments(db, scope).Where(row => requested.Contains(row.SourceId!.Value) &&
                (row.Acquisition != null && row.Acquisition!.Phase == MediaRecoveryPhase.Available && !row.Acquisition!.Damaged ||
                 selected.Any(peer => peer.Id == row.Observation.Message.PeerId)))
                .Select(row => row.SourceId!.Value).Distinct().ToHashSet();
            var scopeObservations = current.OfType<ObservationId>().Distinct().ToArray();
            var positions = scopeObservations.Length == 0 ? [] : EmojiDocuments(db, scope)
                .Where(row => scopeObservations.Contains(row.ObservationId)).GroupBy(row => row.ObservationId)
                .Select(rows => new { Observation = rows.Key, Position = rows.Max(row => row.Position) + 1 })
                .ToDictionary(row => row.Observation, row => row.Position);
            return new(db, previous, positions);
        }

        internal bool Record(Peer chat, MessageObservationRow target, CaptureInput input)
        {
            bool added = false;
            foreach (var reference in References(input))
            {
                var key = new SourceMediaId(reference.Document);
                if (!saved.Add(key))
                    continue;
                int position = positions.GetValueOrDefault(target.Id, FirstPosition);
                positions[target.Id] = position + 1;
                var id = new MediaRevisionId(db.AllocateId());
                db.Add(new MediaRevision
                {
                    WorkspaceId = chat.WorkspaceId, AccountId = chat.AccountId, Id = id,
                    ObservationId = target.Id, Position = position, Kind = CapturedMediaKind.CustomEmoji, SourceId = key,
                    FileName = "Telegram custom emoji", ProtectedLocator = reference.ProtectedReference.ToArray(),
                });
                AddJob(db, chat, ArchiveJobKind.Media, FormattableString.Invariant($"media:{id.Value}"), id);
                added = true;
            }
            return added;
        }

        private static ImmutableArray<CapturedEmojiOriginal> References(CaptureInput input) => input switch
        {
            MessageObservation { State: PresentMessage state } when !state.CustomEmoji.IsDefaultOrEmpty => state.CustomEmoji,
            ReactionObservation reaction when !reaction.CustomEmoji.IsDefaultOrEmpty => reaction.CustomEmoji,
            _ => [],
        };
    }

    private static IQueryable<MediaRevision> EmojiDocuments(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<MediaRevision>(scope).Where(row => row.Kind == CapturedMediaKind.CustomEmoji && row.SourceId != null);

    private static IQueryable<MediaRevision> ReaderAttachments(ArchiveDbContext db, AccountArchive scope,
        bool includeHistoricalPlaceholders = false)
    {
        var attachments = db.InAccount<MediaRevision>(scope).Where(row => row.Kind != CapturedMediaKind.CustomEmoji);
        if (includeHistoricalPlaceholders)
            return attachments;
        var recovered = RecoveredDetails(db, scope);
        var obsolete = LegacyPlaceholderAttachments(attachments)
            .Where(item => recovered.Any(row => row.ObservationId == item.ObservationId));
        return attachments.Where(item => item.Kind != CapturedMediaKind.Other || !obsolete.Any(row => row.Id == item.Id));
    }

    private static IQueryable<MediaRevision> LegacyPlaceholderAttachments(IQueryable<MediaRevision> attachments) =>
        attachments.Where(item => item.Kind == CapturedMediaKind.Other && item.SourceId == null &&
            item.Mime == null && item.FileName == null && item.Length == null && item.DisplayKind == null &&
            item.Width == null && item.Height == null && item.DurationSeconds == null &&
            item.ProtectedLocator == null && item.ProtectedMetadata == null && item.Acquisition == null);

    private static IEnumerable<string?> EmojiInText(IReadOnlyList<ArchivedTextEntity>? entities) =>
        entities?.Where(item => item.Kind == ArchivedTextKind.CustomEmoji).Select(item => item.Value) ?? [];

    private static IEnumerable<string> EmojiInReactions(ReaderReactionSnapshot snapshot) =>
        snapshot.Counts.Where(item => item.Kind == ArchivedReactionKind.CustomEmoji).Select(item => item.Value);

    private static IReadOnlyDictionary<string, ReaderCustomEmoji>? ReadCustomEmoji(ArchiveDbContext db, AccountArchive scope,
        IEnumerable<string?> values)
    {
        var ids = values.Select(CapturedEmojiOriginal.ReadId).OfType<long>().Distinct().Select(id => new SourceMediaId(id)).ToArray();
        if (ids.Length == 0)
            return null;
        return EmojiDocuments(db, scope).Where(row => ids.Contains(row.SourceId!.Value) && row.Acquisition != null &&
                row.Acquisition!.Phase == MediaRecoveryPhase.Available && !row.Acquisition!.Damaged)
            .Select(row => new { Source = row.SourceId!.Value, row.Id, row.Acquisition!.Preview, row.Acquisition!.DisplayAlt })
            .ToArray().GroupBy(row => row.Source)
            .ToDictionary(group => group.Key.Value.ToString(CultureInfo.InvariantCulture), group =>
            {
                var row = group.MinBy(item => item.Id.Value)!;
                return new ReaderCustomEmoji(row.Id.Value, row.Preview switch
                {
                    OriginalPreviewType.Webm => ReaderCustomEmojiFormat.Video,
                    OriginalPreviewType.Png or OriginalPreviewType.Webp => ReaderCustomEmojiFormat.Image,
                    _ => ReaderCustomEmojiFormat.Tgs,
                }, row.DisplayAlt);
            }, StringComparer.Ordinal);
    }
}
