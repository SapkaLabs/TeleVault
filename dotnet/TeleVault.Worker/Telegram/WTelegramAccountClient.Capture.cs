using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    internal async Task<TelegramCommonPosition> ReadCommonPositionAsync()
    {
        await _client.ConnectAsync();
        var state = await _client.Updates_GetState();
        _session.ThrowIfSaveFailed();
        return new TelegramCommonPosition(state.pts, state.qts, state.seq, state.date);
    }

    internal async Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
    {
        _session.ThrowIfSaveFailed();
        await _client.ConnectAsync();
        var response = await _client.Updates_GetDifference(saved.Pts, saved.Date, saved.Qts, pts_limit: 128);
        _session.ThrowIfSaveFailed();
        return ReadDifference().Common(response, saved);
    }

    internal async Task<TelegramDifferencePage<int>> ReadChannelDifferenceAsync(long channelId, long accessHash, int saved)
    {
        _session.ThrowIfSaveFailed();
        await _client.ConnectAsync();
        var channel = new InputChannel(channelId, accessHash);
        var response = await _client.Updates_GetChannelDifference(channel, filter: null, pts: saved, limit: 128);
        _session.ThrowIfSaveFailed();
        return ReadDifference().Channel(response, new Storage.TelegramPeer(Storage.TelegramPeerKind.Channel, channelId), saved);
    }

    private TelegramDifference ReadDifference() => new(new TelegramObservationMapper(_session.ProtectCaptureRecord));
}
