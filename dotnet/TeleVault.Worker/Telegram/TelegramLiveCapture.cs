using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal interface ITelegramLiveSource
{
    Task<TelegramCommonPosition> ReadCommonPositionAsync();
    Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved);
    Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers);
}

internal sealed record TelegramChannelRead(TelegramDifferencePage<int> Page, ImmutableArray<byte> ProtectedPeers);

internal sealed class TelegramCaptureUnavailableException(DateTimeOffset retryAt, bool floodWait = false) : IOException("Telegram live capture is unavailable.")
{
    internal DateTimeOffset RetryAt { get; } = retryAt;
    internal bool FloodWait { get; } = floodWait;
}

internal sealed class TelegramSourceAuthorizationLostException() : IOException("The Telegram account requires a fresh sign-in.");

/// <summary>Fetches from the committed position and publishes the entire page in one archive transaction.</summary>
internal sealed class TelegramLiveCapture(ICaptureArchive archive)
{
    internal async Task ReceiveAsync(LiveCaptureAuthority authority, ITelegramLiveSource source)
    {
        var resume = archive.ReadLiveResume(authority.Scope);
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        if (checkpoint.Common.Pts == 0)
        {
            var initial = await source.ReadCommonPositionAsync();
            if (initial.Pts <= 0 || initial.Qts < 0 || initial.Seq < 0 || initial.Date <= DateTime.UnixEpoch)
                throw new InvalidDataException("Telegram returned an invalid starting receive position.");
            var initialized = new EligibleCheckpoint((checkpoint with { Common = initial }).Write(), resume.ProtectedPeers);
            archive.CommitLive(new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), initialized, [], CaptureCoverage.Unverified));
            return;
        }

        var difference = await source.ReadCommonDifferenceAsync(checkpoint.Common);
        if (resume.Receiving && difference.Eligible == checkpoint.Common && difference.Inputs.IsEmpty && difference.Coverage is null)
            return;
        if (difference.Eligible is null && checkpoint.CommonHole)
            return;

        var next = checkpoint with
        {
            Common = difference.Eligible ?? checkpoint.Common,
            CommonHole = difference.Eligible is null || checkpoint.CommonHole,
        };
        var proposed = new EligibleCheckpoint(next.Write(), resume.ProtectedPeers);
        archive.CommitLive(new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, difference.Inputs, difference.Coverage));
    }

    internal async Task ReceiveChannelAsync(LiveCaptureAuthority authority, ITelegramLiveSource source, TelegramPeer channel)
    {
        var resume = archive.ReadLiveResume(authority.Scope);
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        int? saved = checkpoint.Channels.TryGetValue(channel.Id, out int pts) && pts > 0 ? pts : null;
        var recovered = await source.ReadChannelAsync(channel, saved, resume.ProtectedPeers);
        if (recovered is null)
            return;
        var page = recovered.Page;
        if (resume.Receiving && saved == page.Eligible && page.Inputs.IsEmpty && page.Coverage is null &&
            recovered.ProtectedPeers.AsSpan().SequenceEqual(resume.ProtectedPeers.AsSpan()))
            return;
        if (page.Eligible is null && checkpoint.ChannelHoles.Contains(channel.Id))
            return;

        var next = page.Eligible is { } eligible
            ? checkpoint with { Channels = checkpoint.Channels.SetItem(channel.Id, eligible) }
            : checkpoint with { ChannelHoles = checkpoint.ChannelHoles.Add(channel.Id) };
        var proposed = new EligibleCheckpoint(next.Write(), recovered.ProtectedPeers);
        archive.CommitLive(new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, page.Inputs, page.Coverage));
    }
}
