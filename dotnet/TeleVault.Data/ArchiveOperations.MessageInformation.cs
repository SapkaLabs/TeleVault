using System.Globalization;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderMessageInformation ReadMessageInformation(AccountArchive scope, ReaderAnchor anchor, long? applicationUser = null, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(anchor.Message);
        return _database.ReadViewer(db =>
        {
            var summary = RequireChat(db, scope, anchor.Chat);
            var peer = new PeerId(anchor.Chat);
            var source = new SourceMessageId(anchor.Message);
            var state = (from current in db.InAccount<CurrentConversation>(scope)
                         join document in db.InAccount<SearchDocument>(scope) on current.MessageId equals document.MessageId
                         join content in db.InAccount<MessageObservationRow>(scope) on document.ObservationId equals content.Id
                         where current.PeerId == peer && current.SourceId == source
                         select new
                         {
                             current.ObservationId, current.SentAt, current.Observation.Deleted, current.TopicId,
                             current.Observation.Batch.ObservedAt, Provenance = current.Observation.Batch.Origin,
                             Content = content.Id, content.EditedAt, content.SenderId, content.SenderKind, content.SenderDisplay, content.ReplyTo,
                             content.ReplyPeerKind, content.ReplyPeer, content.ReplyQuote,
                             content.Forwarded, content.ForwardKind, content.ForwardPeer, content.ForwardPost,
                         }).SingleOrDefault() ?? throw MissingTarget();

            var media = ReaderMediaFor(db, scope, [state.Content], includeAll: true).GetValueOrDefault(state.Content, []);
            var revisions = media.Select(item => new MediaRevisionId(item.Id)).ToArray();
            var derivatives = db.InAccount<ArchivedCompressedCopy>(scope).Where(row => revisions.Contains(row.MediaId))
                .Select(row => new { row.MediaId, row.InputBytes, row.OutputBytes, row.VerifiedAt }).AsEnumerable()
                .Select(row => new ReaderCompressedCopy(row.MediaId.Value, row.InputBytes, row.OutputBytes, row.VerifiedAt,
                    ReaderCompressedCopy.Provenance)).ToArray();
            var forwardSource = state.Forwarded ? new ReaderForwardSource(state.ForwardKind, state.ForwardPeer?.Value, state.ForwardPost?.Value) : null;
            var relationships = new ReaderMessage(anchor, state.ObservationId.Value, null, state.SentAt, state.EditedAt,
                state.ObservedAt, state.SenderDisplay, null, state.ReplyTo?.Value, state.Deleted, 0, [], ForwardSource: forwardSource,
                ReplyPeer: ReadReplyPeer(state.ReplyPeerKind, state.ReplyPeer), ReplyQuote: ReadReplyQuote(state.ReplyQuote));
            var permitted = PermittedPeers(db, scope, applicationUser);
            var reply = ReaderReplies(db, scope, [relationships], permitted).GetValueOrDefault(anchor);
            long? replyTo = state.ReplyPeer is not null && reply?.Anchor is null ? null : state.ReplyTo?.Value;
            var forward = forwardSource is null ? null :
                ReaderForwards(db, scope, [relationships], permitted).GetValueOrDefault(forwardSource) ?? new(null, null);

            var pins = db.InAccount<ArchivedPin>(scope).Where(row => row.PeerId == peer && row.SourceId == source);
            bool pinned = !state.Deleted && pins.OrderByDescending(row => row.Id).Select(row => row.Pinned).FirstOrDefault();
            var pin = pinned ? ReaderPinStatus.Current : pins.Any(row => row.Pinned) ? ReaderPinStatus.Earlier : ReaderPinStatus.None;
            var sourceChat = db.InAccount<Peer>(scope).Where(row => row.Id == peer).Select(row => row.SourceId).Single();
            var connected = state.SenderKind == TelegramPeerKind.User && state.SenderId is { } sender
                ? ReadConnectedAuthors(db, scope, applicationUser, [new(sender.Value)]).GetValueOrDefault(new(sender.Value))
                : null;
            return new ReaderMessageInformation(anchor, summary.AccountName, summary.Name, state.SenderDisplay,
                sourceChat.Value.ToString(CultureInfo.InvariantCulture), state.SenderId?.Value.ToString(CultureInfo.InvariantCulture),
                state.SentAt, state.EditedAt, state.Deleted ? state.ObservedAt : null, state.ObservedAt, state.Provenance,
                state.ObservationId.Value, state.Content.Value, state.TopicId, pin, replyTo, reply, forward, media,
                ConnectedAuthor: connected, CompressedCopies: derivatives);
        }, cancellation);
    }
}
