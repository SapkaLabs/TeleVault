using TeleVault.Worker.Storage;
using static TeleVault.Worker.Telegram.TelegramAccountPhase;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramAccounts
{
    private const int ClientFaultLimit = 3;
    private static readonly TimeSpan CaptureDiagnosticInterval = TimeSpan.FromMinutes(1);

    private void QueueStartupVerification(TelegramAccountSnapshot account, AccountRuntime runtime)
    {
        var auth = account.Authorization;
        if (runtime.Recovery is VerifyCaptureClient { FromStartup: true } && auth.Phase is Connected)
        {
            runtime.Recovery = null;
            runtime.LiveRetryAt = default;
            runtime.TelegramRetryAt = default;
            liveness?.RecordRetry(account.Scope, auth.Generation, null);
        }
        if (auth is not { TelegramUser: not null, Registration: not null,
                Phase: Interrupted { Problem: { Kind: TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait } problem } })
            return;
        runtime.Recovery = new VerifyCaptureClient(auth.Generation, true);
        runtime.LiveRetryAt = CaptureNow + CaptureBackoff(1);
        if (problem.Kind == TelegramLoginProblem.Wait && problem.RetryAt is { } telegramRetryAt)
            runtime.TelegramRetryAt = Max(runtime.TelegramRetryAt, telegramRetryAt);
        ReportCaptureRetry(account.Scope, auth.Generation, runtime);
    }

    private bool TryScheduleCaptureRecovery(AccountArchive scope, AccountRuntime runtime, DateTimeOffset now)
    {
        if (runtime.Recovery is not { } recovery)
            return false;
        if (runtime.Pending is { IsCompleted: false } || runtime.Bulk is { IsCompleted: false })
            return true;

        var account = Read(scope);
        if (account.Authorization.Generation != recovery.Generation)
        {
            runtime.Recovery = null;
            return false;
        }

        if (recovery is RetireRevokedClient)
        {
            Schedule(runtime, async () =>
            {
                await RetireCaptureClientAsync(runtime);
                lock (_state)
                    if (runtime.Recovery == recovery)
                        runtime.Recovery = null;
                return true;
            });
            return true;
        }

        if (recovery is VerifyCaptureClient verification && CanVerifyCapture(account, verification) &&
            Max(runtime.TelegramRetryAt, runtime.LiveRetryAt) <= now)
            Schedule(runtime, () => RecoverCaptureAsync(account.Scope, runtime, verification));
        return true;
    }

    private bool CanVerifyCapture(TelegramAccountSnapshot account, VerifyCaptureClient recovery) =>
        account.Authorization is { TelegramUser: not null, Registration: not null } authorization &&
        authorization.Generation == recovery.Generation && (recovery.FromStartup
            ? authorization.Phase is Interrupted { Problem.Kind: TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait }
            : authorization.Phase is Connected { Paused: false } && (archive.ReadTelegramLivePlan(account.Scope) is { HasSelection: true } ||
                archive.ReadActiveOwnMessageCleanup(account.Scope) is not null));

    private async Task<bool> RecoverCaptureAsync(AccountArchive scope, AccountRuntime runtime, VerifyCaptureClient recovery)
    {
        await RetireCaptureClientAsync(runtime);
        ITelegramAccountClient? client;
        lock (_state)
        {
            var account = Read(scope);
            if (_stopping || runtime.Recovery != recovery || !CanVerifyCapture(account, recovery))
                return false;
            client = MountClient(runtime, account);
        }

        var reply = client is null ? new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable) : await client.VerifyAsync();
        TelegramAccountSnapshot? revoke = null;
        lock (_state)
        {
            var account = Read(scope);
            var auth = account.Authorization;
            if (_stopping || runtime.Recovery != recovery || auth.Generation != recovery.Generation ||
                auth.Phase is not (Connected or Interrupted { Problem.Kind: TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait }))
                return false;

            switch (reply)
            {
                case TelegramLoginReply.Authorized success when success.TelegramUserId == auth.TelegramUser:
                    if (recovery.FromStartup)
                        Save(account, auth with { Phase = new Connected(auth.WasPaused) });
                    runtime.ConnectionFaults = 0;
                    runtime.LiveRetryAt = default;
                    runtime.BulkRetryAt = default;
                    runtime.NextLiveTurn = default;
                    runtime.Recovery = null;
                    ReportCaptureRetry(scope, auth.Generation, runtime);
                    break;
                case TelegramLoginReply.Authorized:
                    revoke = Save(account, auth with { Attempt = null, UnconfirmedLogin = false,
                        Phase = new Revoking(new(TelegramLoginProblem.IdentityMismatch)) });
                    runtime.Recovery = null;
                    FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
                    liveness?.RecordRetry(scope, auth.Generation, null);
                    break;
                case TelegramLoginReply.Failed { Problem: TelegramLoginProblem.FreshLoginRequired }:
                    SaveFreshLoginRequired(account, runtime);
                    break;
                case TelegramLoginReply.Failed { Problem: TelegramLoginProblem.Wait, RetryAt: { } retryAt }:
                    runtime.TelegramRetryAt = Max(runtime.TelegramRetryAt, retryAt);
                    AddCaptureFailure(runtime, DiagnosticPhase.SourceConnection, DiagnosticOutcome.Backoff, CaptureNow);
                    ReportCaptureRetry(scope, auth.Generation, runtime);
                    break;
                default:
                    var now = CaptureNow;
                    int failures = Math.Min(recovery.Failures + 1, 16);
                    runtime.LiveRetryAt = now + CaptureBackoff(failures);
                    runtime.Recovery = recovery with { Failures = failures };
                    AddCaptureFailure(runtime, DiagnosticPhase.SourceConnection, DiagnosticOutcome.Unavailable, now);
                    ReportCaptureRetry(scope, auth.Generation, runtime);
                    break;
            }
        }

        if (revoke is not null)
            await RevokeAsync(runtime, revoke);
        return true;
    }

    private async Task RetireCaptureClientAsync(AccountRuntime runtime)
    {
        try { await runtime.RetireAsync(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or AggregateException)
        {
            // The client reference is cleared before disposal. A failed disposal cannot return it to service.
            diagnostics?.TeardownFailed(DiagnosticPhase.DisposeTelegramClient, error);
        }
    }

    private void RecordLiveFailure(LiveCaptureAuthority authority, AccountRuntime runtime, DiagnosticPhase phase,
        DiagnosticOutcome outcome, DateTimeOffset suggestedRetry, bool connectionFault)
    {
        lock (_state)
        {
            if (_stopping || runtime.Recovery is not null || archive.ReadTelegramDiscoveryAuthority(authority.Scope) != authority)
                return;

            var now = CaptureNow;
            long failures = AddCaptureFailure(runtime, phase, outcome, now);
            runtime.LiveRetryAt = Max(runtime.NextLiveTurn, Max(suggestedRetry, now + CaptureBackoff((int)Math.Min(failures, 16))));
            archive.MarkTelegramCaptureInterrupted(authority);
            if (connectionFault && ++runtime.ConnectionFaults >= ClientFaultLimit)
            {
                archive.FenceTelegramCapture(authority.Scope);
                runtime.Recovery = new VerifyCaptureClient(authority.Generation, false);
            }
            else if (!connectionFault)
            {
                runtime.ConnectionFaults = 0;
            }
            ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
        }
    }

    private void DelayTelegram(LiveCaptureAuthority authority, AccountRuntime runtime, DateTimeOffset retryAt, DiagnosticPhase phase)
    {
        lock (_state)
        {
            if (_stopping || Read(authority.Scope).Authorization is not { Phase: Connected } account ||
                account.Generation != authority.Generation)
                return;

            runtime.TelegramRetryAt = Max(runtime.TelegramRetryAt, retryAt);
            archive.MarkTelegramCaptureInterrupted(authority);
            AddCaptureFailure(runtime, phase, DiagnosticOutcome.Backoff, CaptureNow);
            ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
        }
    }

    private void CaptureContacted(LiveCaptureAuthority authority, AccountRuntime runtime)
    {
        lock (_state)
        {
            if (_stopping || runtime.Recovery is not null || archive.ReadTelegramDiscoveryAuthority(authority.Scope) != authority)
                return;

            liveness?.Record(authority);
            runtime.ConnectionFaults = 0;
            runtime.LiveRetryAt = default;
            if (runtime.TelegramRetryAt <= CaptureNow)
            {
                runtime.TelegramRetryAt = default;
                FlushCaptureFailures(runtime, DiagnosticEvent.CaptureResumed);
            }
            ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
        }
    }

    private void CaptureAuthorizationLost(LiveCaptureAuthority authority, AccountRuntime runtime, Guid operation)
    {
        lock (_state)
        {
            var account = Read(authority.Scope);
            if (_stopping || account.Authorization.Generation != authority.Generation || account.Authorization.Phase is not Connected)
                return;

            archive.MarkTelegramCaptureInterrupted(authority);
            diagnostics?.Write(new(DiagnosticLevel.Warn, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDisconnected,
                operation, Outcome: DiagnosticOutcome.AccessDenied));
            SaveFreshLoginRequired(account, runtime);
        }
    }

    private void SaveFreshLoginRequired(TelegramAccountSnapshot account, AccountRuntime runtime)
    {
        var auth = account.Authorization;
        Save(account, auth with { Attempt = null, Registration = null, UnconfirmedLogin = false,
            Phase = new Interrupted(new(TelegramLoginProblem.FreshLoginRequired)) });
        runtime.Recovery = new RetireRevokedClient(auth.Generation);
        runtime.LiveRetryAt = default;
        runtime.ConnectionFaults = 0;
        FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
        liveness?.RecordRetry(account.Scope, auth.Generation, null);
    }

    private void ReportCaptureRetry(AccountArchive scope, long generation, AccountRuntime runtime)
    {
        var deadline = Max(runtime.TelegramRetryAt, runtime.LiveRetryAt);
        DashboardCaptureRetry? retry = deadline == default ? null
            : new(deadline, deadline == runtime.TelegramRetryAt ? DashboardCaptureRetryScope.Telegram
                : runtime.Recovery is VerifyCaptureClient ? DashboardCaptureRetryScope.Connection : DashboardCaptureRetryScope.LiveCapture);
        liveness?.RecordRetry(scope, generation, retry);
    }

    private long AddCaptureFailure(AccountRuntime runtime, DiagnosticPhase phase, DiagnosticOutcome outcome, DateTimeOffset now)
    {
        if (runtime.CaptureFailures is not { } failure || (failure.Phase, failure.Outcome) != (phase, outcome))
        {
            FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
            failure = new(Guid.NewGuid(), phase, outcome, now, now, 0, null);
        }

        failure = failure with { Last = now, Count = failure.Count + 1 };
        if (failure.ReportedCount is null || now - failure.First >= CaptureDiagnosticInterval &&
            (failure.LastReport is null || now - failure.LastReport >= CaptureDiagnosticInterval))
        {
            WriteCaptureFailures(failure, DiagnosticEvent.TelegramRetry);
            failure = failure with { ReportedCount = failure.Count, LastReport = now };
        }
        runtime.CaptureFailures = failure;
        return failure.Count;
    }

    private void FlushCaptureFailures(AccountRuntime runtime, DiagnosticEvent outcome)
    {
        if (runtime.CaptureFailures is { } failure && (outcome == DiagnosticEvent.CaptureResumed || failure.ReportedCount != failure.Count))
            WriteCaptureFailures(failure, outcome);
        runtime.CaptureFailures = null;
    }

    private void WriteCaptureFailures(CaptureFailureSeries failure, DiagnosticEvent outcome) =>
        diagnostics?.Write(new(outcome == DiagnosticEvent.CaptureResumed ? DiagnosticLevel.Info : DiagnosticLevel.Warn,
            DiagnosticComponent.Capture, outcome, failure.Operation, Outcome: failure.Outcome, Count: failure.Count,
            Phase: failure.Phase, FirstOccurredAt: failure.First, LastOccurredAt: failure.Last));

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left >= right ? left : right;

    private static TimeSpan CaptureBackoff(int failures)
    {
        double delay = Math.ScaleB(1, Math.Min(failures - 1, 5));
        return TimeSpan.FromSeconds(delay * (1 + Random.Shared.NextDouble() / 4));
    }

    private abstract record CaptureRecovery(long Generation);
    private sealed record VerifyCaptureClient(long Generation, bool FromStartup, int Failures = 0) : CaptureRecovery(Generation);
    private sealed record RetireRevokedClient(long Generation) : CaptureRecovery(Generation);
    private sealed record CaptureFailureSeries(Guid Operation, DiagnosticPhase Phase, DiagnosticOutcome Outcome,
        DateTimeOffset First, DateTimeOffset Last, long Count, long? ReportedCount, DateTimeOffset? LastReport = null);
}
