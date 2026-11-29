using TeleVault.Worker.Storage;
using static TeleVault.Worker.Telegram.TelegramAccountPhase;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramAccounts
{
    private const int ClientFaultLimit = 3;
    private static readonly TimeSpan CaptureDiagnosticInterval = TimeSpan.FromMinutes(1);

    private void ResetCaptureGeneration(AccountRuntime runtime, AccountArchive scope, long generation)
    {
        FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
        runtime.Recovery = null;
        runtime.TelegramRetryAt = default;
        runtime.MediaRetryAt = default;
        runtime.LiveRetryAt = default;
        runtime.BulkRetryAt = default;
        runtime.NextLiveTurn = default;
        runtime.NextLiveStream = 0;
        runtime.NextFolderAttempt = default;
        runtime.ChannelRetryAt.Clear();
        runtime.ConnectionFaults = 0;
        liveness?.RecordRetry(scope, generation, null);
    }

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

        if (recovery is PendingRevocation)
        {
            if (account.Authorization.Phase is Revoking { Problem.Kind: TelegramLoginProblem.Wait } &&
                Max(runtime.TelegramRetryAt, RetryAt(account.Authorization.Phase)) <= now)
                StartRevocation(runtime, account);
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
            ? authorization.Phase is Connected or Interrupted { Problem.Kind: TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait }
            : authorization.Phase is Connected { Paused: false });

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

        TelegramLoginReply reply;
        var budget = CaptureBudget(runtime);
        try
        {
            reply = client is null ? new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable) : await budget.ReadAsync(client.VerifyAsync);
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            reply = new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable);
        }
        catch (OperationCanceledException) when (budget.Lifetime.IsCancellationRequested)
        {
            return false;
        }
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
                    PersistTelegramWait(account, runtime.TelegramRetryAt);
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
        catch (Exception error) when (error is IOException or InvalidOperationException or AggregateException or TimeoutException)
        {
            // The client reference is cleared before disposal. A failed disposal cannot return it to service.
            diagnostics?.TeardownFailed(DiagnosticPhase.DisposeTelegramClient, error);
        }
    }

    private void RecordLiveFailure(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget, DiagnosticPhase phase,
        DiagnosticOutcome outcome, DateTimeOffset suggestedRetry, bool connectionFault)
    {
        lock (_state)
        {
            if (!IsCurrentCapture(authority, runtime, budget))
                return;

            var now = CaptureNow;
            long failures = AddCaptureFailure(runtime, phase, outcome, now);
            runtime.LiveRetryAt = Max(runtime.NextLiveTurn, Max(suggestedRetry, now + CaptureBackoff((int)Math.Min(failures, 16))));
            archive.MarkTelegramCaptureInterrupted(authority);
            if (connectionFault && ++runtime.ConnectionFaults >= ClientFaultLimit)
            {
                archive.FenceTelegramCapture(authority.Scope);
                runtime.Recovery = new VerifyCaptureClient(authority.Generation, false);
                runtime.CancelCapture();
            }
            else if (!connectionFault)
            {
                runtime.ConnectionFaults = 0;
            }
            ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
        }
    }

    private void CaptureRequestHung(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget, DiagnosticPhase phase)
    {
        lock (_state)
        {
            if (!IsCurrentCapture(authority, runtime, budget))
                return;

            runtime.ConnectionFaults = ClientFaultLimit - 1;
            RecordLiveFailure(authority, runtime, budget, phase, DiagnosticOutcome.Transport, CaptureNow, connectionFault: true);
        }
    }

    private bool IsCurrentCapture(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget) =>
        !_stopping && runtime.Recovery is null && !budget.Lifetime.IsCancellationRequested &&
        budget.Lifetime == runtime.ClientLifetime && archive.ReadTelegramDiscoveryAuthority(authority.Scope) == authority;

    private void DelayTelegram(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget,
        DateTimeOffset retryAt, DiagnosticPhase phase)
    {
        lock (_state)
        {
            var account = Read(authority.Scope);
            if (_stopping || budget.Lifetime.IsCancellationRequested || budget.Lifetime != runtime.ClientLifetime ||
                account.Authorization is not { Phase: Connected } auth || auth.Generation != authority.Generation)
                return;

            runtime.TelegramRetryAt = Max(runtime.TelegramRetryAt, retryAt);
            PersistTelegramWait(account, runtime.TelegramRetryAt);
            archive.MarkTelegramCaptureInterrupted(authority);
            AddCaptureFailure(runtime, phase, DiagnosticOutcome.Backoff, CaptureNow);
            ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
        }
    }

    private void PersistTelegramWait(TelegramAccountSnapshot account, DateTimeOffset deadline)
    {
        deadline = RoundUpDeadline(deadline);
        var auth = account.Authorization;
        if (auth.Phase is Connected connected && (connected.CaptureRetryAt is null || connected.CaptureRetryAt < deadline))
            Save(account, auth with { Phase = connected with { CaptureRetryAt = deadline } });
        else if (auth.Phase is Interrupted { Problem.Kind: TelegramLoginProblem.Wait or TelegramLoginProblem.ServiceUnavailable } suspended &&
                 (suspended.Problem.RetryAt is null || suspended.Problem.RetryAt < deadline))
            Save(account, auth with { Phase = new Interrupted(new(TelegramLoginProblem.Wait, deadline)) });
    }

    private void CaptureContacted(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget)
    {
        lock (_state)
        {
            if (!IsCurrentCapture(authority, runtime, budget))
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

    private void CaptureAuthorizationLost(LiveCaptureAuthority authority, AccountRuntime runtime, TelegramRequestBudget budget, Guid operation)
    {
        lock (_state)
        {
            if (!IsCurrentCapture(authority, runtime, budget))
                return;
            var account = Read(authority.Scope);

            archive.MarkTelegramCaptureInterrupted(authority);
            if (!SaveFreshLoginRequired(account, runtime, authority))
                return;
            diagnostics?.Write(new(DiagnosticLevel.Warn, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDisconnected,
                operation, Outcome: DiagnosticOutcome.AccessDenied));
        }
    }

    private bool SaveFreshLoginRequired(TelegramAccountSnapshot account, AccountRuntime runtime, LiveCaptureAuthority? authority = null)
    {
        var auth = account.Authorization;
        if (archive.TrySaveTelegramAuthorization(account, auth with { Attempt = null, Registration = null, UnconfirmedLogin = false,
                Phase = new Interrupted(new(TelegramLoginProblem.FreshLoginRequired)) }, authority) is null)
            return false;
        runtime.Recovery = new RetireRevokedClient(auth.Generation);
        runtime.CancelCapture();
        runtime.LiveRetryAt = default;
        runtime.ConnectionFaults = 0;
        FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
        liveness?.RecordRetry(account.Scope, auth.Generation, null);
        return true;
    }

    private void ReportCaptureRetry(AccountArchive scope, long generation, AccountRuntime runtime)
    {
        var now = CaptureNow;
        var deadline = Max(runtime.TelegramRetryAt, runtime.LiveRetryAt);
        DashboardCaptureRetry? retry = null;
        if (deadline > now)
            retry = new(deadline, deadline == runtime.TelegramRetryAt ? DashboardCaptureRetryScope.Telegram
                : runtime.Recovery is VerifyCaptureClient ? DashboardCaptureRetryScope.Connection : DashboardCaptureRetryScope.LiveCapture);
        else
        {
            DateTimeOffset? peer = runtime.ChannelRetryAt.Values.Where(at => at > now).Select(at => (DateTimeOffset?)at).Min();
            if (peer is { } at && (runtime.MediaRetryAt <= now || at <= runtime.MediaRetryAt))
                retry = new(at, DashboardCaptureRetryScope.Peer);
            else if (runtime.MediaRetryAt > now)
                retry = new(runtime.MediaRetryAt, DashboardCaptureRetryScope.OriginalTransfer);
        }
        liveness?.RecordRetry(scope, generation, retry);
    }

    private long AddCaptureFailure(AccountRuntime runtime, DiagnosticPhase phase, DiagnosticOutcome outcome, DateTimeOffset now)
    {
        var key = (phase, outcome);
        if (!runtime.CaptureFailures.TryGetValue(key, out var failure))
            failure = new(Guid.NewGuid(), phase, outcome, now, now, 0, null);

        failure = failure with { Last = now, Count = failure.Count + 1 };
        if (failure.ReportedCount is null || now - failure.First >= CaptureDiagnosticInterval &&
            (failure.LastReport is null || now - failure.LastReport >= CaptureDiagnosticInterval))
        {
            WriteCaptureFailures(failure, DiagnosticEvent.TelegramRetry);
            failure = failure with { ReportedCount = failure.Count, LastReport = now };
        }
        runtime.CaptureFailures[key] = failure;
        return failure.Count;
    }

    private void FlushCaptureFailures(AccountRuntime runtime, DiagnosticEvent outcome)
    {
        foreach (var failure in runtime.CaptureFailures.Values)
            if (outcome == DiagnosticEvent.CaptureResumed || failure.ReportedCount != failure.Count)
                WriteCaptureFailures(failure, outcome);
        runtime.CaptureFailures.Clear();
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
    private sealed record PendingRevocation(long Generation, bool ReplaceClient) : CaptureRecovery(Generation);
    private sealed record CaptureFailureSeries(Guid Operation, DiagnosticPhase Phase, DiagnosticOutcome Outcome,
        DateTimeOffset First, DateTimeOffset Last, long Count, long? ReportedCount, DateTimeOffset? LastReport = null);
}
