using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public LiveResume ReadLiveResume(AccountArchive scope) => _database.Read(db =>
    {
        var row = db.InAccount<SourceCheckpoint>(scope).SingleOrDefault();
        return row is null ? new LiveResume(0, [], []) : new(row.Receipt.Value,
            ImmutableArray.Create(row.Position), ImmutableArray.Create(row.ProtectedPeers),
            row.Connection == CaptureConnection.Receiving);
    });

    public (string Connection, bool KnownGap)? ReadTelegramCaptureHealth(AccountArchive scope) =>
        _database.Read<(string, bool)?>(db =>
        {
            var peers = db.InAccount<Peer>(scope);
            var controls = db.InAccount<AccountControl>(scope);
            var row = db.InAccount<SourceCheckpoint>(scope).Select(checkpoint => new
            {
                checkpoint.Connection,
                Selected = peers.Any(peer => peer.Selected),
                Gap = controls.Any(control => control.HasKnownCaptureGap)
            }).SingleOrDefault();
            return row is null || !row.Selected ? null : (row.Connection switch
            {
                CaptureConnection.Connecting => "connecting",
                CaptureConnection.Receiving => "receiving",
                CaptureConnection.Interrupted => "interrupted",
                _ => throw new InvalidDataException("Invalid Telegram capture connection state."),
            }, row.Gap);
        });

    public CaptureCommit CommitLive(LiveCaptureBatch batch)
    {
        batch.Validate();
        var scope = batch.Authority.Scope;
        return _database.Write(db =>
        {
            if (!HasAuthority(db, batch.Authority))
                return CaptureCommit.Fenced;

            var delivery = new CaptureDeliveryId(batch.Delivery);
            var receipt = new CaptureReceipt(batch.PreviousReceipt + 1);
            var previous = db.InAccount<CaptureBatch>(scope).SingleOrDefault(row => row.Delivery == delivery);
            if (previous is not null)
                return previous.Receipt == receipt ? CaptureCommit.AlreadyCommitted : CaptureCommit.ConflictingDelivery;

            var resume = db.InAccount<SourceCheckpoint>(scope).SingleOrDefault();
            if ((resume?.Receipt.Value ?? 0) != batch.PreviousReceipt)
                return CaptureCommit.Fenced;

            long now = CaptureTime;
            var record = RecordBatch(db, batch.Authority, delivery, receipt, now, ReaderProvenance.Live, batch.Inputs);
            var coverage = batch.Coverage ?? (record.Ambiguous ? CaptureCoverage.Ambiguous : null);
            if (coverage is { } reason)
                RecordCoverage(db, scope, record.Id, reason, now);
            if (record.Changed || coverage.HasValue || resume?.Connection != CaptureConnection.Receiving)
                Notify(db, scope, ArchiveResource.Archive, record.ChangedChats);

            resume ??= NewCheckpoint(db, scope);
            resume.Receipt = receipt;
            resume.Connection = CaptureConnection.Receiving;
            resume.Generation = new(batch.Authority.Generation);
            if (batch.Checkpoint is { } checkpoint)
            {
                resume.Position = checkpoint.Position.ToArray();
                resume.ProtectedPeers = checkpoint.ProtectedPeers.ToArray();
            }

            return CaptureCommit.Committed;
        });
    }

    private static bool HasAuthority(ArchiveDbContext db, LiveCaptureAuthority authority, bool allowPaused = false)
    {
        var generation = new OwnershipGeneration(authority.Generation);
        var control = new ControlRevision(authority.ControlRevision);
        var policy = new PolicyRevision(authority.PolicyRevision);
        return db.InAccount<AccountControl>(authority.Scope).Any(row => row.Generation == generation &&
            row.Revision == control && row.PolicyRevision == policy && row.SourceEnabled && (allowPaused || !row.Paused));
    }

    public bool TryApplyTelegramPolicy(LiveCaptureAuthority authority) => _database.Write(db =>
    {
        if (!HasAuthority(db, authority))
            return false;
        var revision = new PolicyRevision(authority.PolicyRevision);
        var policy = db.InAccount<CapturePolicy>(authority.Scope).Single();
        if (policy.Desired == revision && policy.Applied != revision)
        {
            policy.Applied = revision;
            Notify(db, authority.Scope, ArchiveResource.Account);
        }
        return true;
    });

    public void MarkTelegramCaptureInterrupted(LiveCaptureAuthority authority) => Write(db =>
    {
        if (!HasAuthority(db, authority))
            return;
        var scope = authority.Scope;
        var current = db.InAccount<SourceCheckpoint>(scope).SingleOrDefault() ?? NewCheckpoint(db, scope);
        if (current.Connection == CaptureConnection.Interrupted)
            return;
        current.Connection = CaptureConnection.Interrupted;
        current.Generation = new(authority.Generation);
        RecordCoverage(db, scope, null, CaptureCoverage.Interrupted, Now);
        Notify(db, scope, ArchiveResource.Archive);
    });

    public void FenceTelegramCapture(AccountArchive scope) => Write(db =>
    {
        var control = db.InAccount<AccountControl>(scope).SingleOrDefault(row => row.SourceEnabled);
        if (control is null)
            return;
        control.Revision = new(checked(control.Revision.Value + 1));
        Requeue(db, scope);
    });

    public void ScheduleTelegramReconciliation(LiveCaptureAuthority authority) => Write(db =>
    {
        if (HasAuthority(db, authority) && EnqueueReconciliation(db, authority.Scope, Now))
            Notify(db, authority.Scope, ArchiveResource.Work);
    });

    private static SourceCheckpoint NewCheckpoint(ArchiveDbContext db, AccountArchive scope) => db.Add(
        new SourceCheckpoint { WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId) }).Entity;

    private static (CaptureBatchId Id, bool Changed, bool Ambiguous, HashSet<PeerId> ChangedChats) RecordBatch(
        ArchiveDbContext db, LiveCaptureAuthority authority,
        CaptureDeliveryId delivery, CaptureReceipt? receipt, long now, ReaderProvenance origin, ImmutableArray<CaptureInput> inputs,
        IReadOnlySet<ObservationId>? verifiedRecoveries = null)
    {
        var scope = authority.Scope;
        var batch = db.Add(new CaptureBatch
        {
            WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), Id = new(db.AllocateId()),
            Generation = new(authority.Generation), PolicyRevision = new(authority.PolicyRevision),
            ControlRevision = new(authority.ControlRevision), Delivery = delivery, Receipt = receipt, Origin = origin, ObservedAt = now,
        }).Entity;
        if (inputs.IsEmpty)
            return (batch.Id, false, false, []);

        var peerIds = inputs.Select(InputPeer).Where(peer => peer is not null)
            .Select(peer => new SourcePeerId(peer!.Id)).Distinct().ToArray();
        var peers = db.InAccount<Peer>(scope).Where(row => row.Selected && peerIds.Contains(row.SourceId))
            .ToDictionary(row => new TelegramPeer(row.Kind, row.SourceId.Value));
        var movedPeers = inputs.OfType<TelegramArchiveMembership>().Select(input => new SourcePeerId(input.Peer.Id)).Distinct().ToArray();
        var visibleMoves = movedPeers.Length == 0 ? null : ReaderPeers(db, scope).Where(row => movedPeers.Contains(row.SourceId))
            .ToDictionary(row => new TelegramPeer(row.Kind, row.SourceId.Value));
        var sourceIds = inputs.OfType<MessageObservation>().Select(row => row.MessageId)
            .Concat(inputs.OfType<ReactionObservation>().Where(row => !row.CustomEmoji.IsDefaultOrEmpty).Select(row => row.MessageId))
            .Distinct().Select(id => new SourceMessageId(id)).ToArray();
        var chatIds = peers.Values.Select(row => row.Id).ToArray();
        var messages = db.InAccount<Message>(scope).Where(row => chatIds.Contains(row.PeerId) && sourceIds.Contains(row.SourceId))
            .Include(row => row.Current).ThenInclude(row => row!.Observation)
            .ToDictionary(row => (row.PeerId, row.SourceId));
        var observed = new Dictionary<MessageId, List<MessageObservationRow>>();
        var search = new Dictionary<MessageId, SearchDocument>();
        var pollUpdates = inputs.OfType<PollObservation>().Select(row => row.Poll).Where(id => id != 0).Distinct().ToArray();
        var pollIds = pollUpdates.Concat(inputs.OfType<MessageObservation>().Select(row => (row.State as PresentMessage)?.PollId ?? 0))
            .Where(id => id != 0).Distinct().ToArray();
        var polls = pollIds.Length == 0 ? null : new PollCapture(db, scope, batch, pollIds, pollUpdates);
        var reactionKeys = new HashSet<ReaderAnchor>();
        foreach (var input in inputs)
            if (ReactionEvidence(input) is { } evidence && InputPeer(input) is { } peer && peers.TryGetValue(peer, out var chat))
                reactionKeys.Add(new(chat.Id.Value, evidence.Message));
        var reactions = reactionKeys.Count == 0 ? null : new ReactionCapture(db, batch,
            ReadReactionHeads(db, scope, reactionKeys).ToDictionary(row => new ReaderAnchor(row.Peer, row.Message), row => row.Counts));
        var pins = LoadPinHeads(db, scope, inputs, peers);
        var emoji = EmojiCapture.Start(db, scope, inputs, messages.Values.Select(item => item.Current?.ObservationId));
        var forumPeers = inputs.Where(input => input is ForumTopicObservation or ForumPinOrder or
                MessageObservation { State: PresentMessage { TopicDetails: not null } }).Select(InputPeer).OfType<TelegramPeer>()
            .Distinct().Where(peers.ContainsKey).Select(peer => peers[peer].Id).ToArray();
        var forums = forumPeers.Length == 0 ? null : new ForumCapture(db, scope, batch, forumPeers);
        var profiles = GroupProfileCapture.Start(db, scope, batch.Id.Value, now, inputs, peers);
        bool changed = false, ambiguous = false;
        var changedChats = new HashSet<PeerId>();

        for (int ordinal = 0; ordinal < inputs.Length; ordinal++)
        {
            var input = inputs[ordinal];
            var peer = InputPeer(input);
            Peer? chat = peer is not null && peers.TryGetValue(peer, out var matched) ? matched : null;
            bool chatChanged = false;
            var outcome = input switch
            {
                OutsideMessageArchive => InputOutcome.OutsideMessageArchive,
                UnresolvedCapture when peer is null || chat is not null => InputOutcome.Unresolved,
                MessageObservation when chat is not null => InputOutcome.Captured,
                PollObservation poll when polls is not null && polls.IsCaptured(poll) => RecordPoll(polls, poll, ordinal),
                ReactionObservation when chat is not null => InputOutcome.OutsideMessageArchive,
                PinObservation when chat is not null => InputOutcome.OutsideMessageArchive,
                ForumTopicObservation or ForumPinOrder when chat is not null => InputOutcome.OutsideMessageArchive,
                PeerProfileObservation profile when chat is not null && RecordPeerProfile(db, scope, chat.Id, profile.Profile, now)
                    => InputOutcome.Captured,
                PeerProfileObservation when chat is not null => InputOutcome.OutsideMessageArchive,
                GroupRosterObservation roster when chat is not null && profiles?.RecordRoster(chat, roster) == true => InputOutcome.Captured,
                GroupRosterObservation when chat is not null => InputOutcome.OutsideMessageArchive,
                GroupMembershipObservation membership when chat is not null &&
                    profiles?.RecordMembership(chat, membership) == true => InputOutcome.Captured,
                GroupMembershipObservation when chat is not null => InputOutcome.OutsideMessageArchive,
                TelegramArchiveMembership move => RecordTelegramArchiveMove(move),
                _ => InputOutcome.OutsidePolicy,
            };
            int? sourceMessage = input switch
            {
                MessageObservation message => message.MessageId,
                UnresolvedCapture unresolved => unresolved.MessageId,
                PollObservation poll => poll.MessageId,
                ReactionObservation reaction => reaction.MessageId,
                PinObservation pin => pin.MessageId,
                _ => null,
            };
            ObservationId? repeated = null;
            if (chat is not null && forums?.Record(chat, input) == true)
            {
                if (input is ForumTopicObservation or ForumPinOrder)
                    outcome = InputOutcome.Captured;
                chatChanged = true;
            }
            if (chat is not null && input is MessageObservation incoming)
            {
                if (incoming.State is PresentMessage { Topic: not null } && (chat.TelegramForum is null || origin == ReaderProvenance.Live))
                    chat.TelegramForum = true;
                (outcome, repeated) = ObserveMessage(chat, incoming, ordinal);
                chatChanged |= profiles?.RecordMessage(chat, incoming) == true;
            }
            if (chat is not null && reactions is not null && ReactionEvidence(input) is { } evidence &&
                reactions.Record(chat.Id, evidence.Message, evidence.Set, ordinal))
            {
                if (input is ReactionObservation)
                    outcome = InputOutcome.Captured;
                chatChanged = true;
            }
            if (chat is not null && emoji is not null && sourceMessage is { } emojiMessage &&
                messages.TryGetValue((chat.Id, new(emojiMessage)), out var emojiOwner) &&
                (observed.GetValueOrDefault(emojiOwner.Id)?.LastOrDefault(row => !row.Deleted) ?? emojiOwner.Current?.Observation) is { } target &&
                emoji.Record(chat, target, input))
                chatChanged = true;
            if (chat is not null && PinEvidence(input) is { } pinEvidence && RecordPin(db, batch, chat.Id, pinEvidence, pins))
            {
                if (input is PinObservation)
                    outcome = InputOutcome.Captured;
                chatChanged = true;
            }

            // Reconciliation repeats have no new observation. Other effects of this item still commit.
            if (origin != ReaderProvenance.Reconciliation || outcome != InputOutcome.Repeated)
            {
                var keepIdentity = outcome != InputOutcome.OutsidePolicy;
                db.Add(new CaptureInputRow
                {
                    WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId, BatchId = batch.Id, Ordinal = ordinal,
                    Outcome = outcome, PeerKind = keepIdentity ? peer?.Kind : null,
                    SourcePeerId = keepIdentity && peer is not null ? new(peer.Id) : null,
                    SourceMessageId = keepIdentity && sourceMessage.HasValue ? new(sourceMessage.Value) : null,
                    ProtectedEvidence = outcome == InputOutcome.Unresolved && input is UnresolvedCapture unresolvedInput
                        ? unresolvedInput.ProtectedEvidence.ToArray() : null,
                    RepeatedObservationId = repeated,
                });
            }
            changed |= chatChanged || outcome == InputOutcome.Captured;
            if (chat is not null && (chatChanged || outcome is InputOutcome.Captured or InputOutcome.Unresolved))
                changedChats.Add(chat.Id);
            ambiguous |= outcome == InputOutcome.Unresolved;
        }
        return (batch.Id, changed, ambiguous, changedChats);

        InputOutcome RecordPoll(PollCapture capture, PollObservation poll, int ordinal)
        {
            if (!capture.Record(poll.Poll, poll.Details, ordinal))
                return InputOutcome.OutsideMessageArchive;
            changedChats.UnionWith(capture.Chats(poll.Poll));
            return InputOutcome.Captured;
        }

        InputOutcome RecordTelegramArchiveMove(TelegramArchiveMembership move)
        {
            if (visibleMoves is null || !visibleMoves.TryGetValue(move.Peer, out var moved))
                return InputOutcome.OutsidePolicy;
            if (moved.TelegramArchived == move.Archived)
                return InputOutcome.OutsideMessageArchive;
            moved.TelegramArchived = move.Archived;
            changedChats.Add(moved.Id);
            return InputOutcome.Captured;
        }

        (InputOutcome, ObservationId?) ObserveMessage(Peer chat, MessageObservation incoming, int ordinal)
        {
            var key = (chat.Id, new SourceMessageId(incoming.MessageId));
            if (!messages.TryGetValue(key, out var message))
            {
                message = db.Add(new Message
                {
                    WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId,
                    Id = new(db.AllocateId()), PeerId = chat.Id, SourceId = key.Item2,
                }).Entity;
                messages[key] = message;
            }

            if (!observed.TryGetValue(message.Id, out var priorInBatch))
                observed.Add(message.Id, priorInBatch = []);
            var transition = incoming.Transition;
            bool history = origin != ReaderProvenance.Live;
            var identityBytes = incoming.SourceIdentity.ToArray();
            var stream = transition is null ? (SourceStreamId?)null : new(transition.ChannelId);
            var current = message.Current?.Observation;
            // The recovery job already matched this source payload to the original current observation in this transaction.
            bool verifiedRecovery = current is not null && verifiedRecoveries?.Contains(current.Id) == true;
            // A matching current observation is sufficient on this history path because no repeat row points to it.
            if (!verifiedRecovery && origin == ReaderProvenance.Reconciliation && current is not null &&
                current.SourceIdentity.AsSpan().SequenceEqual(identityBytes))
                return (InputOutcome.Repeated, null);

            ObservationId? repeated = null;
            if (!verifiedRecovery && (history || transition is not null))
            {
                repeated = priorInBatch.FirstOrDefault(row => row.SourceIdentity.AsSpan().SequenceEqual(identityBytes) &&
                    (history || row.StreamKind == transition!.Kind && row.StreamId == stream && row.Pts == transition.Pts))?.Id;
                if (repeated is null && db.Entry(message).State != EntityState.Added)
                {
                    var matching = db.InAccount<MessageObservationRow>(scope)
                        .Where(row => row.MessageId == message.Id && row.SourceIdentity == identityBytes);
                    if (!history)
                        matching = matching.Where(row => row.StreamId == stream && row.Pts == transition!.Pts && row.StreamKind == transition.Kind);
                    repeated = matching.OrderBy(row => row.Id).Select(row => (ObservationId?)row.Id).FirstOrDefault();
                }
            }
            if (repeated is { } prior)
                return (InputOutcome.Repeated, prior);

            var present = incoming.State as PresentMessage;
            bool deleted = incoming.State is DeletedMessage;
            var disposition = verifiedRecovery ? ObservationDisposition.Current : history && current is { Deleted: true }
                ? ObservationDisposition.Historical : ChooseDisposition(current, transition, deleted);
            var observation = db.Add(new MessageObservationRow
            {
                WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId, Id = new(db.AllocateId()),
                MessageId = message.Id, BatchId = batch.Id, Ordinal = ordinal, Disposition = disposition,
                StreamId = stream, StreamKind = transition?.Kind, Pts = transition?.Pts,
                SourceIdentity = identityBytes, Deleted = deleted, Body = present?.Body, SentAt = present?.SentAt,
                TextEntities = present is { } content && !content.Entities.IsDefaultOrEmpty ? JsonSerializer.Serialize(content.Entities) : null,
                Detail = present?.Detail is { } detail ? ArchivedDetailJson.Write(detail) : null,
                PollId = present?.PollId,
                TopicId = present is null ? null : present.Topic ?? message.Current?.TopicId ??
                    (chat.TelegramForum == true ? CapturedForumTopic.GeneralId : null),
                Album = present?.Album, Forwarded = present?.Forward is not null, ForwardKind = present?.Forward?.Peer?.Kind,
                ForwardPeer = present?.Forward?.Peer is { } forward ? new(forward.Id) : null,
                ForwardPost = present?.Forward?.Post is > 0 and { } post ? new(post) : null,
                EditedAt = present?.EditedAt, SenderKind = present?.Sender?.Kind,
                SenderId = present?.Sender is { } sender ? new(sender.Id) : null, SenderDisplay = present?.SenderDisplay,
                Outgoing = present?.Outgoing, ReplyTo = present?.ReplyTo is { } reply ? new(reply) : null,
                ReplyPeerKind = present?.ReplyPeer?.Kind, ReplyPeer = present?.ReplyPeer is { } replyPeer ? new(replyPeer.Id) : null,
                ReplyQuote = present?.ReplyQuote is { } quote ? JsonSerializer.Serialize(quote) : null,
            }).Entity;
            priorInBatch.Add(observation);
            if (disposition == ObservationDisposition.Current)
            {
                polls?.ChangeOwner(current?.PollId, present?.PollId, incoming.Peer, chat.Id, incoming.MessageId);
                if (!search.TryGetValue(message.Id, out var document) && current is not null)
                    document = db.InAccount<SearchDocument>(scope).SingleOrDefault(row => row.MessageId == message.Id);
                search[message.Id] = Project(db, message, observation, document);
                if (present?.Detail is ArchivedMessageDetail.Service { Event: ArchivedServiceKind.Migration, RelatedId: { } counterpart })
                    RecordObservedMigration(db, scope, chat, counterpart, observation, now);
            }

            if (present is not null)
            {
                if (present.PollId is { } poll && present.Detail is ArchivedMessageDetail.Poll details)
                    polls?.Record(poll, details, ordinal);
                MediaRevision[] priorMedia = present.Media.IsEmpty || current is null || disposition != ObservationDisposition.Current
                    ? [] : ReadPriorMedia(db, scope, current.Id);
                for (int position = 0; position < present.Media.Length; position++)
                {
                    var media = present.Media[position];
                    var priorMediaRevision = priorMedia.SingleOrDefault(prior => prior.Position == position && SameAttachment(prior, media));
                    var revision = new MediaRevision
                    {
                        WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId, Id = new(db.AllocateId()),
                        ObservationId = observation.Id, Position = position, Kind = media.Kind,
                        SourceId = media.SourceId is { } source ? new(source) : null,
                        Mime = media.Mime, FileName = media.FileName, Length = media.Length,
                        DisplayKind = media.DisplayKind, Width = media.Width, Height = media.Height, DurationSeconds = media.DurationSeconds,
                        Thumbnail = media.Thumbnail?.Jpeg.ToArray(),
                        ProtectedLocator = Bytes(media.ProtectedLocator), ProtectedMetadata = Bytes(media.ProtectedMetadata),
                        SourceVariant = media.SourceVariant,
                        PriorIdenticalRevisionId = priorMediaRevision?.Id,
                    };
                    db.Add(revision);
                    if (revision.ProtectedLocator is not null)
                        AddJob(db, chat, ArchiveJobKind.Media, FormattableString.Invariant($"media:{revision.Id.Value}"), revision.Id);
                }
            }

            return (disposition == ObservationDisposition.Unresolved ? InputOutcome.Unresolved : InputOutcome.Captured, null);
        }
    }

    private static MediaRevision[] ReadPriorMedia(ArchiveDbContext db, AccountArchive scope, ObservationId observation)
    {
        var pending = db.Set<MediaRevision>().Local.Where(row => row.WorkspaceId.Value == scope.WorkspaceId &&
            row.AccountId.Value == scope.AccountId && row.ObservationId == observation && db.Entry(row).State == EntityState.Added);
        var saved = db.InAccount<MediaRevision>(scope).Where(row => row.ObservationId == observation);
        return [.. pending, .. saved];
    }

    private static bool SameAttachment(MediaRevision prior, CapturedMedia incoming) =>
        prior.Kind == incoming.Kind && prior.SourceId is { } source && source.Value == incoming.SourceId &&
        prior.Length is { } length && length == incoming.Length &&
        prior.ProtectedLocator is not null && !incoming.ProtectedLocator.IsDefaultOrEmpty &&
        (incoming.Kind == CapturedMediaKind.Document ||
         incoming.Kind == CapturedMediaKind.Photo && incoming.SourceVariant is not null && prior.SourceVariant == incoming.SourceVariant);

    private static TelegramPeer? InputPeer(CaptureInput input) => input switch
    {
        MessageObservation message => message.Peer,
        UnresolvedCapture unresolved => unresolved.Peer,
        PollObservation poll => poll.Peer,
        ReactionObservation reaction => reaction.Peer,
        PinObservation pin => pin.Peer,
        ForumTopicObservation topic => topic.Peer,
        ForumPinOrder order => order.Peer,
        PeerProfileObservation profile => profile.Peer,
        GroupRosterObservation roster => roster.Peer,
        GroupMembershipObservation membership => membership.Peer,
        TelegramArchiveMembership archive => archive.Peer,
        _ => null,
    };

    private static (int Message, ArchiveReactionSet Set)? ReactionEvidence(CaptureInput input) => input switch
    {
        ReactionObservation reaction => (reaction.MessageId, reaction.Reactions),
        MessageObservation { State: PresentMessage { Reactions: { } set } } message => (message.MessageId, set),
        _ => null,
    };

    private static void RecordObservedMigration(ArchiveDbContext db, AccountArchive scope, Peer peer, string counterpart,
        MessageObservationRow observation, long now)
    {
        if (!long.TryParse(counterpart, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out long id) || id <= 0 || peer.Kind is not (TelegramPeerKind.Group or TelegramPeerKind.Channel))
            return;
        bool predecessor = peer.Kind == TelegramPeerKind.Group;
        var kind = predecessor ? TelegramPeerKind.Channel : TelegramPeerKind.Group;
        var source = new SourcePeerId(id);
        var matched = db.InAccount<Peer>(scope).SingleOrDefault(row => row.Kind == kind && row.SourceId == source);
        if (matched is null)
            return;
        var before = predecessor ? peer : matched;
        var after = predecessor ? matched : peer;
        var changes = db.InAccount<ChatMigration>(scope);
        if (db.Set<ChatMigration>().Local.Any(row => row.WorkspaceId == peer.WorkspaceId && row.AccountId == peer.AccountId &&
                (row.PredecessorId == before.Id || row.SuccessorId == after.Id)) ||
            changes.Any(row => row.PredecessorId == before.Id || row.SuccessorId == after.Id))
            return;
        db.Add(new ChatMigration
        {
            WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, PredecessorId = before.Id, SuccessorId = after.Id,
            State = after.Selected ? ReaderMigrationState.Verified : ReaderMigrationState.KeptUnselected, ObservedAt = now,
            Evidence = JsonSerializer.SerializeToUtf8Bytes(new { Observation = observation.Id.Value, Side = peer.Kind }),
        });
    }

    private static byte[]? Bytes(ImmutableArray<byte> bytes) => bytes.IsDefaultOrEmpty ? null : bytes.ToArray();

    private static ObservationDisposition ChooseDisposition(MessageObservationRow? current, SourceTransition? incoming, bool deleted)
    {
        if (current is null)
            return ObservationDisposition.Current;
        if (current.StreamId?.Value == incoming?.ChannelId && current.Pts is { } previous && incoming is not null)
        {
            if (incoming.Pts < previous)
                return ObservationDisposition.Historical;
            if (incoming.Pts == previous || current.Deleted && !deleted)
                return ObservationDisposition.Unresolved;
            return ObservationDisposition.Current;
        }
        return current.StreamId is null && incoming is not null && (!current.Deleted || deleted)
            ? ObservationDisposition.Current : ObservationDisposition.Unresolved;
    }

    private static SearchDocument Project(ArchiveDbContext db, Message message, MessageObservationRow observation,
        SearchDocument? document)
    {
        var current = message.Current;
        if (current is null)
        {
            current = new CurrentConversation
            {
                WorkspaceId = message.WorkspaceId, AccountId = message.AccountId, MessageId = message.Id,
                PeerId = message.PeerId, SourceId = message.SourceId,
                ObservationId = observation.Id, Observation = observation, SentAt = observation.SentAt,
                TopicId = observation.TopicId,
            };
            db.Add(current);
            message.Current = current;
        }
        else
        {
            current.ObservationId = observation.Id;
            current.Observation = observation;
            current.SentAt = observation.SentAt ?? (observation.Deleted ? current.SentAt : null);
            current.TopicId = observation.TopicId ?? current.TopicId;
        }

        document ??= db.Add(new SearchDocument
        {
            Id = new(message.Id.Value), WorkspaceId = message.WorkspaceId, AccountId = message.AccountId,
            PeerId = message.PeerId, MessageId = message.Id, SourceId = message.SourceId, ObservationId = observation.Id,
        }).Entity;
        if (observation.Body is not null || !observation.Deleted)
        {
            document.Body = observation.Body ?? "";
            document.ObservationId = observation.Id;
        }
        document.Deleted = observation.Deleted;
        document.SentAt = current.SentAt;
        document.TopicId = current.TopicId;
        return document;
    }

    public void RebuildProjections(AccountArchive scope) => Write(db =>
    {
        RequireReaderAccount(db, scope);
        db.InAccount<SearchDocument>(scope).ExecuteDelete();
        db.InAccount<CurrentConversation>(scope).ExecuteDelete();
        var resolutions = db.InAccount<ObservationResolution>(scope);
        var observations = db.InAccount<MessageObservationRow>(scope).Where(row =>
            (resolutions.Where(resolution => resolution.ObservationId == row.Id).OrderByDescending(resolution => resolution.Id)
                .Select(resolution => (ObservationDisposition?)resolution.Disposition).FirstOrDefault() ?? row.Disposition)
            == ObservationDisposition.Current);
        var after = new ObservationId(0);
        while (true)
        {
            var page = observations.Where(row => row.Id > after).OrderBy(row => row.Id).Take(512).ToList();
            if (page.Count == 0)
                break;
            var ids = page.Select(row => row.MessageId).Distinct().ToArray();
            var messages = db.InAccount<Message>(scope).Where(row => ids.Contains(row.Id))
                .Include(row => row.Current).ThenInclude(row => row!.Observation).ToDictionary(row => row.Id);
            var documents = db.InAccount<SearchDocument>(scope).Where(row => ids.Contains(row.MessageId))
                .ToDictionary(row => row.MessageId);
            foreach (var row in page)
                documents[row.MessageId] = Project(db, messages[row.MessageId], row, documents.GetValueOrDefault(row.MessageId));

            db.SaveChanges();
            db.ChangeTracker.Clear();
            after = page[^1].Id;
        }
        _database.RebuildSearch(db);
    });

    private static void RecordCoverage(ArchiveDbContext db, AccountArchive scope, CaptureBatchId? batch, CaptureCoverage reason,
        long now, bool recoverHistory = true)
    {
        var control = db.InAccount<AccountControl>(scope).Single();
        if (batch.HasValue)
            (control.CoverageBatchId, control.BatchCoverage) = (batch, reason);
        control.HasKnownCaptureGap |= reason != CaptureCoverage.Unverified;

        db.Add(new CoverageInterval
        {
            WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), Id = new(db.AllocateId()),
            BatchId = batch, Reason = reason, At = now,
        });
        if (reason != CaptureCoverage.Unverified)
            EnqueueReconciliation(db, scope, now, recoverHistory);
    }

    private const int RoutineReconciliationPages = 3;
    private const int ReconciliationIntervalSeconds = 300;

    private static bool EnqueueReconciliation(ArchiveDbContext db, AccountArchive scope, long now, bool recoverHistory = false)
    {
        var jobs = db.InAccount<ArchiveJob>(scope);
        var active = jobs.Where(job => job.Kind == ArchiveJobKind.Reconciliation &&
            (job.Status <= ArchiveJobStatus.NeedsAttention || job.Status == ArchiveJobStatus.Paused))
            .ToList().ToLookup(job => job.PeerId);
        var peers = db.InAccount<Peer>(scope).Where(peer => peer.Selected).ToList();
        long bucket = now / ReconciliationIntervalSeconds;
        bool changed = false;

        foreach (var peer in peers)
        {
            var pending = active[peer.Id].Concat(db.Set<ArchiveJob>().Local.Where(job =>
                db.Entry(job).State == EntityState.Added && job.WorkspaceId == peer.WorkspaceId &&
                job.AccountId == peer.AccountId && job.PeerId == peer.Id && job.Kind == ArchiveJobKind.Reconciliation)).ToArray();
            if (pending.Length != 0)
            {
                if (recoverHistory)
                {
                    foreach (var job in pending.Where(job => job.HistoryPageLimit.HasValue))
                    {
                        job.HistoryPageLimit = null;
                        changed = true;
                    }
                }
                continue;
            }

            if (!recoverHistory && peer.LastRoutineReconciliationBucket >= bucket)
                continue;
            var target = recoverHistory
                ? FormattableString.Invariant($"chat:{peer.Id.Value}:recovery:{now}:{db.AllocateId()}")
                : FormattableString.Invariant($"chat:{peer.Id.Value}:interval:{bucket}");
            if (!Enqueue(db, peer, ArchiveJobKind.Reconciliation, target, recoverHistory ? null : RoutineReconciliationPages))
                continue;
            if (!recoverHistory)
                peer.LastRoutineReconciliationBucket = bucket;
            changed = true;
        }

        return changed;
    }

    private static bool Enqueue(ArchiveDbContext db, Peer peer, ArchiveJobKind kind, string target, int? historyPageLimit = null)
    {
        if (db.Set<ArchiveJob>().Local.Any(row => row.WorkspaceId == peer.WorkspaceId && row.AccountId == peer.AccountId &&
            row.Kind == kind && row.Target == target) ||
            db.InAccount<ArchiveJob>(Scope(peer)).Any(row => row.Kind == kind && row.Target == target))
            return false;
        AddJob(db, peer, kind, target, null, historyPageLimit);
        return true;
    }

    private static void AddJob(ArchiveDbContext db, Peer peer, ArchiveJobKind kind, string target, MediaRevisionId? media,
        int? historyPageLimit = null) =>
        db.Add(new ArchiveJob
        {
            WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, Id = new(db.AllocateId()),
            Kind = kind, Target = target, PeerId = peer.Id, MediaId = media, HistoryPageLimit = historyPageLimit,
        });
}
