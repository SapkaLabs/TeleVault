using System.Collections.Immutable;
using System.Text.Json;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramReceiveCheckpoint(TelegramCommonPosition Common, ImmutableDictionary<long, int> Channels,
    bool CommonHole, bool SecondaryHole, ImmutableHashSet<long> ChannelHoles)
{
    internal static TelegramReceiveCheckpoint Empty { get; } = new(new TelegramCommonPosition(0, 0, 0, DateTime.UnixEpoch),
        ImmutableDictionary<long, int>.Empty, false, false, ImmutableHashSet<long>.Empty);

    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
    };

    internal static TelegramReceiveCheckpoint Read(ImmutableArray<byte> position)
    {
        if (position.IsDefaultOrEmpty)
            return Empty;

        try
        {
            var record = JsonSerializer.Deserialize<CheckpointDocument>(position.AsSpan(), Format);
            if (record is not { Version: 1, Eligible: { Pts: >= 0, Qts: >= 0, Seq: >= 0, Date: >= 0, Channels: not null } state,
                    ChannelHoles: not null } || state.Channels.Any(channel => channel.Id <= 0 || channel.Pts < 0) ||
                state.Channels.DistinctBy(channel => channel.Id).Count() != state.Channels.Length || record.ChannelHoles.Any(id => id <= 0))
                throw new InvalidDataException("The committed Telegram receive position is unsupported or invalid.");

            return new TelegramReceiveCheckpoint(
                new TelegramCommonPosition(state.Pts, state.Qts, state.Seq, DateTimeOffset.FromUnixTimeSeconds(state.Date).UtcDateTime),
                state.Channels.ToImmutableDictionary(channel => channel.Id, channel => channel.Pts),
                record.CommonHole, record.SecondaryHole, record.ChannelHoles.ToImmutableHashSet());
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The committed Telegram receive position is unsupported or invalid.", error);
        }
    }

    internal ImmutableArray<byte> Write()
    {
        var state = new ReceiveState(Common.Pts, Common.Qts, checked((int)new DateTimeOffset(Common.Date).ToUnixTimeSeconds()),
            Common.Seq, Channels.OrderBy(channel => channel.Key).Select(channel => new ChannelState(channel.Key, channel.Value)).ToArray());
        return ImmutableArray.Create(JsonSerializer.SerializeToUtf8Bytes(
            new CheckpointDocument(1, state, CommonHole, SecondaryHole, ChannelHoles.Order().ToArray()), Format));
    }

    private sealed record CheckpointDocument(byte Version, ReceiveState Eligible, bool CommonHole, bool SecondaryHole, long[] ChannelHoles);
    private sealed record ReceiveState(int Pts, int Qts, int Date, int Seq, ChannelState[] Channels);
    private sealed record ChannelState(long Id, int Pts);
}
