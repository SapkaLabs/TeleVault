using System.Net.Sockets;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    public async Task<TelegramCommonPosition> ReadCommonPositionAsync()
    {
        var state = await ReadCaptureAsync(() => _client.Updates_GetState());
        return new TelegramCommonPosition(state.pts, state.qts, state.seq, state.date);
    }

    public async Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
    {
        var response = await ReadCaptureAsync(() => _client.Updates_GetDifference(saved.Pts, saved.Date, saved.Qts, pts_limit: 128));
        return ReadDifference().Common(response, saved);
    }

    internal async Task<TelegramDifferencePage<int>> ReadChannelDifferenceAsync(long channelId, long accessHash, int saved)
    {
        var channel = new InputChannel(channelId, accessHash);
        var response = await ReadCaptureAsync(() => _client.Updates_GetChannelDifference(channel, filter: null, pts: saved, limit: 128));
        return ReadDifference().Channel(response, new TelegramPeer(TelegramPeerKind.Channel, channelId), saved);
    }

    private async Task<T> ReadCaptureAsync<T>(Func<Task<T>> command)
    {
        try
        {
            _session.ThrowIfSaveFailed();
            await _client.ConnectAsync();
            var response = await command();
            _session.ThrowIfSaveFailed();
            return response;
        }
        catch (RpcException error) when (error.Code == 420 && error.X > 0)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(error.X));
        }
        catch (Exception error) when (error is WTException or IOException or SocketException or CryptographicException or RpcException)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(10));
        }
    }

    private TelegramDifference ReadDifference() => new(new TelegramObservationMapper(_session.ProtectCaptureRecord));
}
