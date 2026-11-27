using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal interface ITelegramHistorySource
{
    Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> peers);
}

internal sealed class TelegramHistory(TelegramObservationMapper observations)
{
    internal const int PageSize = TelegramHistoryLimits.PageSize;

    internal TelegramHistoryPage Map(TelegramHistoryRequest request, Messages_MessagesBase response)
    {
        var (users, chats) = response switch
        {
            Messages_Messages common => (common.users, common.chats),
            Messages_ChannelMessages channel => (channel.users, channel.chats),
            _ => throw new InvalidDataException("Telegram returned an unsupported history reply."),
        };
        var messages = response.Messages;
        if (messages.Length > PageSize || request.Before < 0 || request.UpperBound < 0)
            throw new InvalidDataException("Telegram returned an invalid history page.");
        ImmutableArray<CapturedForumTopic> topics = request.Peer.Kind == TelegramPeerKind.Channel && response.Topics is { Length: > 0 } catalog
            ? [.. TelegramForumCatalog.ForPeer(request.Peer, catalog).DistinctBy(topic => topic.id).Take(PageSize).Select(TelegramForumCatalog.ReadTopic)]
            : [];

        int upperBound = request.UpperBound != 0 ? request.UpperBound : messages.Select(message => message.ID).DefaultIfEmpty().Max();
        if (messages.Length == 0)
            return new TelegramHistoryPage(request, NextBefore: 0, upperBound, [], Topics: topics);
        int next = messages.Min(message => message.ID);
        if (next <= 0 || messages.Any(message => message.ID > upperBound || request.Before != 0 && message.ID >= request.Before))
            throw new InvalidDataException("Telegram history did not advance within the requested snapshot.");

        string? Display(Peer peer) => peer is PeerUser
            ? users?.GetValueOrDefault(peer.ID) is { } user ? $"{user.first_name} {user.last_name}".Trim() : null
            : chats?.GetValueOrDefault(peer.ID)?.Title;

        var inputs = messages.Select(message => observations.MapMessage(message, position: null, Display, request.Peer,
            id => users?.GetValueOrDefault(id)));
        return new TelegramHistoryPage(request, next, upperBound, [.. inputs], Topics: topics);
    }
}
