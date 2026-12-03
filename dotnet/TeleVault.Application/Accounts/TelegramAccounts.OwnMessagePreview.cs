using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramAccounts
{
    internal Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(Principal principal, AccountArchive scope,
        OwnMessagePreviewTarget target, OwnMessageWindow window, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report) =>
        AccessAdmission.InAccount(principal, scope, () => SchedulePreview(scope, target, window, cancellation, report), WorkspaceRole.Owner);

    private Task<OwnMessageSourcePreview> SchedulePreview(AccountArchive scope, OwnMessagePreviewTarget target,
        OwnMessageWindow window, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
    {
        lock (_state)
        {
            var account = Read(scope);
            if (account.Authorization is not { Phase: TelegramAccountPhase.Connected, TelegramUser: { } user })
                return Task.FromResult<OwnMessageSourcePreview>(new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable));
            var runtime = Runtime(scope);
            var previous = runtime.Pending;
            if (runtime.OwnMessagePreview is { IsCompleted: false })
                throw new TelegramAccountConflictException();
            if (runtime.TelegramRetryAt > CaptureNow)
                return Task.FromResult<OwnMessageSourcePreview>(new OwnMessageSourcePreview.Unavailable(
                    OwnMessagePreviewProblem.TryAgainLater, runtime.TelegramRetryAt));
            if (runtime.Recovery is not null)
                return Task.FromResult<OwnMessageSourcePreview>(new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable));
            if (runtime.OwnMessagePreviewRetryAt is { } retryAt && retryAt > DateTimeOffset.UtcNow)
                return Task.FromResult<OwnMessageSourcePreview>(new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TryAgainLater, retryAt));
            var pending = Schedule(runtime, () => ReadPreviewAsync(runtime, account, previous, target, user, window, cancellation, report));
            runtime.OwnMessagePreview = pending;
            return pending;
        }
    }

    private async Task<OwnMessageSourcePreview> ReadPreviewAsync(AccountRuntime runtime, TelegramAccountSnapshot account,
        Task? previous, OwnMessagePreviewTarget target, long user, OwnMessageWindow window, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report)
    {
        try
        {
            await DrainCommandAsync(previous);
            cancellation.ThrowIfCancellationRequested();
            IOwnMessagePreviewSource? source;
            lock (_state)
            {
                if (_stopping || runtime.Recovery is not null || runtime.TelegramRetryAt > CaptureNow || !IsCurrent(Read(account.Scope), account))
                    return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable);
                source = MountClient(runtime, account) as IOwnMessagePreviewSource;
            }
            if (source is null)
                return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable);

            var result = await source.PreviewOwnMessagesAsync(target.Peer, user, window,
                archive.ReadLiveResume(account.Scope).ProtectedPeers, cancellation, report);
            lock (_state)
            {
                if (!IsCurrent(Read(account.Scope), account))
                    return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable);
                runtime.OwnMessagePreviewRetryAt = result.RetryAt;
                return result;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TryAgainLater);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TelegramRefused);
        }
    }

    private static bool IsCurrent(TelegramAccountSnapshot current, TelegramAccountSnapshot started) =>
        current.Authorization.Phase is TelegramAccountPhase.Connected &&
        current.Authorization.Generation == started.Authorization.Generation &&
        current.Authorization.TelegramUser == started.Authorization.TelegramUser;
}
