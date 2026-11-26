using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal interface ITelegramDetailSource
{
    Task<IReadOnlyList<MessageObservation>> ReadDetailsAsync(DetailRecoveryRequest request, ImmutableArray<byte> peers);
}

internal sealed partial class WTelegramAccountClient
{
    public async Task<IReadOnlyList<MessageObservation>> ReadDetailsAsync(DetailRecoveryRequest request, ImmutableArray<byte> peers)
    {
        if (request.Messages.Length is < 1 or > DetailRecoveryRequest.BatchSize ||
            request.Messages.Any(id => id <= 0) || request.Messages.Distinct().Count() != request.Messages.Length)
            throw new ArgumentException("Invalid Telegram detail recovery batch.");
        InputMessage[] ids = request.Messages.Select(id => (InputMessage)new InputMessageID { id = id }).ToArray();
        Messages_MessagesBase? response;
        if (request.Peer.Kind == TelegramPeerKind.Channel)
        {
            var peer = HistoryInput(request.Peer, peers);
            if (peer is null)
            {
                await LearnNextPeerPageAsync();
                peer = HistoryInput(request.Peer, peers);
            }
            if (peer is not InputPeerChannel channel)
                return [];
            response = await Read(() => _client.Channels_GetMessages(new InputChannel(channel.channel_id, channel.access_hash), ids));
        }
        else
            response = await Read(() => _client.Messages_GetMessages(ids));
        if (response is null)
            return [];
        var requested = request.Messages.ToHashSet();
        var mapper = new TelegramObservationMapper(_session.ProtectCaptureRecord);
        return response.Messages.Where(message => message is Message or MessageService { action: MessageActionChatEditPhoto } &&
                requested.Contains(message.ID) &&
                TelegramObservationMapper.ReadPeer(message.Peer) == request.Peer)
            .Select(message => mapper.MapMessage(message, null, _ => null, request.Peer))
            .OfType<MessageObservation>().ToArray();

        Task<Messages_MessagesBase?> Read(Func<Task<Messages_MessagesBase>> fetch) => ReadCaptureAsync<Messages_MessagesBase?>(async () =>
        {
            try { return await fetch(); }
            catch (RpcException error) when (error.Message is "CHANNEL_PRIVATE" or "CHANNEL_INVALID" or "FROZEN_PARTICIPANT_MISSING" or
                "MESSAGE_ID_INVALID" or "MSG_ID_INVALID")
            {
                return null;
            }
        });
    }
}
