using System.Collections.Immutable;
using System.Text;

namespace TeleVault.Worker.Storage;

internal sealed record LiveCaptureAuthority(
    AccountArchive Scope, long Generation, long PolicyRevision, long ControlRevision);

internal sealed record LiveResume(long Receipt, ImmutableArray<byte> Position, ImmutableArray<byte> ProtectedPeers, bool Receiving = false);

internal sealed record EligibleCheckpoint(ImmutableArray<byte> Position, ImmutableArray<byte> ProtectedPeers);

internal sealed record LiveCaptureBatch(
    LiveCaptureAuthority Authority,
    long PreviousReceipt,
    Guid Delivery,
    EligibleCheckpoint? Checkpoint,
    ImmutableArray<CaptureInput> Inputs,
    CaptureCoverage? Coverage = null)
{
    internal const int MaxInputs = 4096;
    private const int MaxProtectedBytes = 16 * 1024 * 1024;
    private const int MaxPositionBytes = 2 * 1024 * 1024;

    internal void Validate()
    {
        if (PreviousReceipt < 0 || PreviousReceipt == long.MaxValue || Delivery == Guid.Empty ||
            Inputs.IsDefault || Inputs.Length > MaxInputs ||
            Coverage is { } coverage && !Enum.IsDefined(coverage))
            throw new ArgumentException("Invalid live capture intake.");

        if (Checkpoint is { } checkpoint &&
            (checkpoint.Position.IsDefault || checkpoint.Position.Length > MaxPositionBytes ||
             checkpoint.ProtectedPeers.IsDefault || checkpoint.ProtectedPeers.Length > MaxProtectedBytes))
            throw new ArgumentException("Invalid live recovery checkpoint.");

        foreach (CaptureInput input in Inputs)
        {
            switch (input)
            {
                case MessageObservation message:
                    if (message.MessageId <= 0 || message.SourceIdentity.IsDefaultOrEmpty ||
                        message.SourceIdentity.Length > MaxProtectedBytes ||
                        message.Transition is { ChannelId: not 0 } transition &&
                        (message.Peer.Kind != TelegramPeerKind.Channel || message.Peer.Id != transition.ChannelId))
                        throw new ArgumentException("Invalid source message evidence.");
                    if (message.State is PresentMessage present &&
                        (Encoding.UTF8.GetByteCount(present.Body) > 16 * 1024 ||
                         present.ReplyTo is <= 0 || present.ReplyTo is null && (present.ReplyPeer is not null || present.ReplyQuote is not null) ||
                         present.ReplyQuote is { } quote && (quote.Text.Length is 0 or > CapturedReplyQuote.MaxLength || quote.Entities.IsDefault) ||
                         present.Media.IsDefault || present.Media.Length > MaxInputs ||
                         present.Topic is <= 0 || present.TopicDetails is { } details && !details.IsValid ||
                         !CapturedEmojiOriginal.IsValid(present.CustomEmoji)))
                        throw new ArgumentException("Invalid captured message state.");
                    break;
                case UnresolvedCapture unresolved when unresolved.MessageId is <= 0 ||
                                                       unresolved.ProtectedEvidence.IsDefault ||
                                                       unresolved.ProtectedEvidence.Length > MaxProtectedBytes:
                    throw new ArgumentException("Invalid unresolved source evidence.");
                case ReactionObservation reaction when reaction.MessageId <= 0 || !CapturedEmojiOriginal.IsValid(reaction.CustomEmoji):
                    throw new ArgumentException("Invalid reaction observation anchor.");
                case PinObservation { MessageId: <= 0 } or PinObservation { Pts: <= 0 }:
                    throw new ArgumentException("Invalid captured pin evidence.");
                case ForumTopicObservation topic when !topic.Topic.IsValid:
                    throw new ArgumentException("Invalid captured topic evidence.");
                case ForumPinOrder order when order.Pinned.IsDefault || order.Pinned.Length > MaxInputs || order.Pinned.Any(id => id <= 0):
                    throw new ArgumentException("Invalid captured forum pin order.");
                case PeerProfileObservation profile when !profile.Profile.IsValid:
                    throw new ArgumentException("Invalid captured peer profile.");
            }
        }
    }
}

internal enum CaptureCommit { Committed, AlreadyCommitted, Fenced, ConflictingDelivery }

internal enum CaptureCoverage { Unverified = 1, Interrupted = 2, Ambiguous = 3 }

internal enum TelegramPeerKind { User = 1, Group = 2, Channel = 3 }

internal sealed record TelegramPeer
{
    internal TelegramPeer(TelegramPeerKind kind, long id)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        Kind = kind;
        Id = id;
    }

    internal TelegramPeerKind Kind { get; }
    internal long Id { get; }
}

internal sealed record SourceTransition
{
    internal SourceTransition(long channelId, int pts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channelId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pts);
        ChannelId = channelId;
        Pts = pts;
    }

    internal long ChannelId { get; }
    internal int Pts { get; }
    internal int Kind => ChannelId == 0 ? 1 : 2;
}

internal abstract record CaptureInput;

internal sealed record MessageObservation(
    TelegramPeer Peer, int MessageId, SourceTransition? Transition, ImmutableArray<byte> SourceIdentity,
    CapturedMessageState State, CapturedGroupProfile? SenderProfile = null,
    ImmutableArray<GroupMembershipObservation> Membership = default) : CaptureInput;

internal sealed record CapturedGroupProfile(string? Name, string? Username, string? Bio = null, DiscoveredPeerPhoto? Photo = null)
{
    internal const int NameLimit = 512;
    internal const int UsernameLimit = 128;
    internal const int BioLimit = 4096;
}

internal enum GroupRosterCoverage { Complete = 1, Partial, Hidden, Unavailable }
internal enum GroupMembership { Unknown = 0, Current, Former }
internal enum GroupProfileEvidence { Message = 1, Roster, MembershipEvent }

internal sealed record GroupRosterMember(long User, CapturedGroupProfile? Profile, long? JoinedAt = null);
internal sealed record GroupMembershipObservation(TelegramPeer Peer, long User, GroupMembership Membership, long? SourceAt)
    : CaptureInput;
internal sealed record GroupRosterObservation(TelegramPeer Peer, GroupRosterCoverage Coverage,
    ImmutableArray<GroupRosterMember> Members, int? Version = null) : CaptureInput
{
    internal const int MemberLimit = 400;
}

internal sealed record UnresolvedCapture(
    TelegramPeer? Peer, int? MessageId, ImmutableArray<byte> ProtectedEvidence) : CaptureInput;

internal sealed record OutsideMessageArchive : CaptureInput;
internal sealed record PollObservation(long Poll, TelegramPeer? Peer, int? MessageId, ArchivedMessageDetail.Poll Details) : CaptureInput;
internal sealed record ReactionObservation(TelegramPeer Peer, int MessageId, ArchiveReactionSet Reactions,
    ImmutableArray<CapturedEmojiOriginal> CustomEmoji = default) : CaptureInput;
internal sealed record PinObservation(TelegramPeer Peer, int MessageId, bool Pinned, int Pts) : CaptureInput;
internal sealed record ForumTopicObservation(TelegramPeer Peer, CapturedForumTopic Topic) : CaptureInput;
internal sealed record ForumPinOrder(TelegramPeer Peer, ImmutableArray<int> Pinned) : CaptureInput;
internal sealed record PeerProfileObservation(TelegramPeer Peer, CapturedPeerProfile Profile) : CaptureInput;
internal sealed record TelegramArchiveMembership(TelegramPeer Peer, bool Archived) : CaptureInput;
internal sealed record CapturedPeerProfile(string? Bio, int? Participants)
{
    internal bool IsValid => Bio?.Length is not > 4096 && Participants is not < 0;
}

internal sealed record CapturedForumTopic(int Id, string? Title = null, int? IconColor = null, long? Emoji = null,
    bool? Closed = null, bool? Pinned = null)
{
    internal const int GeneralId = 1;
    internal bool IsValid => Id > 0 && Title?.Length is not > 512 && IconColor is not (< 0 or > 0xFFFFFF);
}

internal abstract record CapturedMessageState;

internal sealed record PresentMessage(
    string Body, ImmutableArray<CapturedMedia> Media, long? SentAt = null, long? EditedAt = null,
    bool? Outgoing = null, int? ReplyTo = null, TelegramPeer? Sender = null, string? SenderDisplay = null,
    ImmutableArray<ArchivedTextEntity> Entities = default, CapturedForward? Forward = null, long? Album = null,
    ArchivedMessageDetail? Detail = null, long? PollId = null, ArchiveReactionSet? Reactions = null, bool Pinned = false,
    int? Topic = null, CapturedForumTopic? TopicDetails = null, ImmutableArray<CapturedEmojiOriginal> CustomEmoji = default,
    TelegramPeer? ReplyPeer = null, CapturedReplyQuote? ReplyQuote = null)
    : CapturedMessageState;

internal sealed record CapturedForward(TelegramPeer? Peer, int? Post);
internal sealed record CapturedReplyQuote(string Text, ImmutableArray<ArchivedTextEntity> Entities)
{
    internal const int MaxLength = 4096;
}

internal enum ArchivedTextKind { Bold, Italic, Underline, Strike, Code, Pre, Quote, Mention, Email, Url, TextUrl, Spoiler, Hashtag, Cashtag, CustomEmoji }
internal sealed record ArchivedTextEntity(ArchivedTextKind Kind, int Offset, int Length, string? Value = null);

internal sealed record DeletedMessage : CapturedMessageState;

internal enum CapturedMediaKind { Photo = 1, Document = 2, Other = 3, CustomEmoji = 4 }
internal enum ArchivedMediaKind { Photo, Video, Animation, RoundVideo, Sticker, Voice, Audio, File, Other }

internal sealed record CapturedMedia(
    CapturedMediaKind Kind, long? SourceId, string? Mime, string? FileName, long? Length,
    ImmutableArray<byte> ProtectedLocator = default, ImmutableArray<byte> ProtectedMetadata = default,
    ArchivedMediaKind? DisplayKind = null, int? Width = null, int? Height = null, double? DurationSeconds = null,
    RetainedAttachmentThumbnail? Thumbnail = null, string? SourceVariant = null);
