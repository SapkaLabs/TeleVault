using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal interface ITelegramLiveSource
{
    Task<TelegramCommonPosition> ReadCommonPositionAsync();
    Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved);
}

internal sealed class TelegramCaptureUnavailableException(DateTimeOffset retryAt) : IOException("Telegram live capture is unavailable.")
{
    internal DateTimeOffset RetryAt { get; } = retryAt;
}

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
}
