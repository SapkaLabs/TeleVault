using TeleVault.Application;
using TeleVault.Contracts;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Storage;
using static TeleVault.Worker.Telegram.TelegramAccountPhase;

namespace TeleVault.Worker.Telegram;

internal enum TelegramAccountControl { Pause, Resume, Disconnect, RetryRevocation, RetryVerification }

internal abstract record TelegramLoginAction
{
    internal sealed record Code(string Value) : TelegramLoginAction;
    internal sealed record Password(string Value) : TelegramLoginAction;
    internal sealed record Resend : TelegramLoginAction;
    internal sealed record RetrySend : TelegramLoginAction;
    internal sealed record Cancel : TelegramLoginAction;

    public sealed override string ToString() => GetType().Name;
}

/// <summary>Owns account commands and one client per authorization generation for the mounted archive.</summary>
internal sealed partial class TelegramAccounts(IArchiveMetadata archive,
    Func<TelegramSessionOwner, bool, ITelegramAccountClient> mount,
    Action<TelegramSessionOwner>? deleteRevokedSession = null, ArchiveMediaDownloader? media = null,
    WorkerDiagnostics? diagnostics = null, CaptureLiveness? liveness = null, TimeProvider? captureClock = null,
    TimeSpan? requestTimeout = null) : IHostedService
{
    private readonly Lock _state = new();
    private readonly Dictionary<AccountArchive, AccountRuntime> _accounts = [];
    private readonly CancellationTokenSource _captureStop = new();
    private readonly SemaphoreSlim _captureWake = new(0, 1);
    private readonly SemaphoreSlim _mediaSlots = new(MediaTransferLimits.ConcurrentFiles, MediaTransferLimits.ConcurrentFiles);
    private readonly TelegramLiveCapture _capture = new(archive, diagnostics);
    private readonly TimeProvider _captureClock = captureClock ?? TimeProvider.System;
    private readonly TimeSpan _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(45);
    private readonly DetailRecoveryOperations _details = new(archive);
    private static readonly TimeSpan ReconciliationInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CapturePollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StopDrainTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ClientDisposeTimeout = TimeSpan.FromSeconds(5);
    private const int ForegroundTurnLimit = 4;
    private Task? _captureLoop;
    private bool _stopping;
    private int _nextBulkAccount;
    private DateTimeOffset CaptureNow => _captureClock.GetUtcNow();

    internal Task<TelegramAccountSnapshot> BeginAsync(Principal principal, AccountArchive scope, string phone) =>
        AccessAdmission.InAccount(principal, scope, () => BeginAsync(scope, phone), WorkspaceRole.Operator);

    private Task<TelegramAccountSnapshot> BeginAsync(AccountArchive scope, string phone)
    {
        if (phone.Length is < 8 or > 16 || phone[0] != '+' || phone[1] == '0' || phone.AsSpan(1).ContainsAnyExceptInRange('0', '9'))
            throw new ArgumentException("Enter a phone number in international format.", nameof(phone));

        lock (_state)
        {
            var current = Read(scope);
            var runtime = Runtime(scope);
            RequireIdle(runtime);
            if (current.Authorization.Phase is not (Disconnected or Interrupted { Problem.Kind: TelegramLoginProblem.FreshLoginRequired }) ||
                archive.ReadTelegramRegistration(scope.WorkspaceId) is not { } registration)
                throw new TelegramAccountConflictException();

            var started = Save(current, current.Authorization with
            {
                Generation = checked(current.Authorization.Generation + 1),
                Attempt = Guid.NewGuid(), Registration = registration, UnconfirmedLogin = true, Phase = new Requesting(),
            });
            ResetCaptureGeneration(runtime, scope, started.Authorization.Generation);
            runtime.Phone = phone;
            return Start(runtime, started, Request.Send, current.Authorization.Phase, phone, fresh: true);
        }
    }

    internal Task<TelegramAccountSnapshot> AdvanceAsync(Principal principal, AccountArchive scope, Guid attempt, TelegramLoginAction action) =>
        AccessAdmission.InAccount(principal, scope, () => AdvanceAsync(scope, attempt, action), WorkspaceRole.Operator);

    private Task<TelegramAccountSnapshot> AdvanceAsync(AccountArchive scope, Guid attempt, TelegramLoginAction action)
    {
        lock (_state)
        {
            var current = Read(scope);
            if (current.Authorization.Attempt != attempt)
                throw new KeyNotFoundException("The Telegram login attempt was not found.");

            var runtime = Runtime(scope);
            var phase = current.Authorization.Phase;
            if (action is TelegramLoginAction.Cancel)
            {
                if (phase is Connected or Disconnected or Revoking || phase is Checking && current.Authorization.TelegramUser.HasValue)
                    throw new TelegramAccountConflictException();
                return StartRevocation(runtime, current);
            }

            RequireIdle(runtime);
            if (RetryAt(phase) > DateTimeOffset.UtcNow)
                throw new TelegramAccountConflictException();

            (Request request, string? input) = (action, phase) switch
            {
                (TelegramLoginAction.Code code, Code waiting) when waiting.Problem?.Kind != TelegramLoginProblem.CodeExpired &&
                    code.Value.Length == waiting.Prompt.Digits && !code.Value.AsSpan().ContainsAnyExceptInRange('0', '9') => (Request.Code, code.Value),
                (TelegramLoginAction.Password { Value.Length: > 0 and <= 512 } password, Password) => (Request.Password, password.Value),
                (TelegramLoginAction.Resend, Code waiting) when waiting.Prompt.ResendAt <= DateTimeOffset.UtcNow => (Request.Resend, null),
                (TelegramLoginAction.RetrySend, Interrupted { Problem.Kind: TelegramLoginProblem.Wait }) when runtime.Phone is { } phone
                    => (Request.Send, phone),
                (TelegramLoginAction.Code, Code) or (TelegramLoginAction.Password, Password)
                    => throw new ArgumentException("The Telegram response does not match the current challenge.", nameof(action)),
                _ => throw new TelegramAccountConflictException(),
            };
            var started = Save(current, current.Authorization with { UnconfirmedLogin = true, Phase = new Requesting() });
            return Start(runtime, started, request, phase, input);
        }
    }

    internal Task<TelegramAccountSnapshot> ControlAsync(Principal principal, AccountArchive scope, TelegramAccountControl control) =>
        AccessAdmission.InAccount(principal, scope, () => ControlAsync(scope, control), WorkspaceRole.Operator);

    private Task<TelegramAccountSnapshot> ControlAsync(AccountArchive scope, TelegramAccountControl control)
    {
        lock (_state)
        {
            var current = Read(scope);
            var runtime = Runtime(scope);
            var phase = current.Authorization.Phase;
            switch (control, phase)
            {
                case (TelegramAccountControl.Pause or TelegramAccountControl.Resume, Connected connected):
                    bool paused = control == TelegramAccountControl.Pause;
                    return Task.FromResult(Save(current, current.Authorization with { WasPaused = paused, Phase = connected with { Paused = paused } }));
                case (TelegramAccountControl.Disconnect, Interrupted { Problem.Kind: TelegramLoginProblem.FreshLoginRequired })
                    when current.Authorization.Registration is null:
                    return Task.FromResult(Save(current, current.Authorization with { Phase = new Disconnected() }));
                case (TelegramAccountControl.Disconnect, Connected or Checking or Interrupted):
                    return StartRevocation(runtime, current);
                case (TelegramAccountControl.RetryRevocation, Revoking { Problem: not null })
                    when RetryAt(phase) <= CaptureNow && runtime.TelegramRetryAt <= CaptureNow:
                    RequireIdle(runtime);
                    return StartRevocation(runtime, current);
                case (TelegramAccountControl.RetryVerification, Interrupted { Problem.Kind:
                    TelegramLoginProblem.OutcomeUnknown or TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait })
                    when runtime.Recovery is null && RetryAt(phase) <= CaptureNow &&
                        Max(runtime.TelegramRetryAt, runtime.LiveRetryAt) <= CaptureNow:
                    RequireIdle(runtime);
                    return StartVerification(runtime, current);
                default:
                    throw new TelegramAccountConflictException();
            }
        }
    }

    internal Task<bool> DiscoverAsync(Principal principal, AccountArchive scope, bool restart) =>
        AccessAdmission.InAccount(principal, scope, () => DiscoverAsync(scope, restart, principal), WorkspaceRole.Operator);

    private Task<bool> DiscoverAsync(AccountArchive scope, bool restart, Principal principal)
    {
        Guid operation = Guid.NewGuid();
        long started = Stopwatch.GetTimestamp();
        diagnostics?.Write(new(DiagnosticLevel.Debug, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDiscoveryStarted, operation));
        lock (_state)
        {
            var account = Read(scope);
            var runtime = Runtime(scope);
            if (runtime.Pending is { IsCompleted: false } || runtime.Recovery is not null ||
                runtime.TelegramRetryAt > CaptureNow || archive.ReadActiveOwnMessageCleanup(scope) is not null)
                throw RejectDiscovery(DiagnosticOutcome.Busy);
            if (account.Authorization.Phase is not Connected ||
                archive.ReadTelegramDiscoveryAuthority(scope) is not { } authority || authority.Generation != account.Authorization.Generation)
                throw RejectDiscovery(DiagnosticOutcome.InvalidState);

            return Schedule(runtime, () => DiscoverPageAsync(runtime, account, restart, principal, authority, operation, started));
        }

        TelegramAccountConflictException RejectDiscovery(DiagnosticOutcome outcome)
        {
            diagnostics?.Write(new(DiagnosticLevel.Warn, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDiscoveryFailed,
                operation, Outcome: outcome, ElapsedMs: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            return new TelegramAccountConflictException();
        }
    }

    private async Task<bool> DiscoverPageAsync(AccountRuntime runtime, TelegramAccountSnapshot account,
        bool restart, Principal principal, LiveCaptureAuthority authority, Guid operation, long started)
    {
        int? published = null;
        int? received = null;
        DiagnosticOutcome? catalogFailure = null;

        try
        {
            var client = MountClient(runtime, account)
                ?? throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.SessionUnavailable);
            bool more = await client.DiscoverAsync(restart, chats =>
            {
                received = chats.Count;
                try
                {
                    bool saved = AccessAdmission.InAccount(principal, account.Scope,
                        () => archive.TryPublishTelegramDiscovery(authority, chats, client.DiscoveredFolders), WorkspaceRole.Operator);
                    if (saved)
                        published = chats.Count;
                    return saved;
                }
                catch (Browser.BrowserAccessExpiredException)
                {
                    return false;
                }
                catch (Exception error) when (error is DbException or IOException or ArgumentException or InvalidOperationException)
                {
                    catalogFailure = error is ArgumentException ? DiagnosticOutcome.InvalidData : DiagnosticEntry.Classify(error);
                    throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.CatalogWrite);
                }
            });
            diagnostics?.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDiscoveryCompleted,
                operation, Outcome: DiagnosticOutcome.Complete, Count: published ?? 0, ElapsedMs: Elapsed()));
            return more;
        }
        catch (Exception error)
        {
            var failure = error as TelegramDiscoveryUnavailableException;
            diagnostics?.Write(new(DiagnosticLevel.Warn, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramDiscoveryFailed,
                operation, Outcome: failure is null ? DiagnosticEntry.Classify(error) : catalogFailure,
                Count: received, ElapsedMs: Elapsed(),
                DiscoveryProblem: failure?.Problem, RpcCode: failure?.RpcCode, RetryAfterSeconds: failure?.RetryAfterSeconds));
            throw;
        }

        long Elapsed() => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_state)
        {
            foreach (long workspace in archive.ReadTelegramWorkspaces())
            foreach (var account in archive.ReadTelegramSetup(workspace).Accounts)
            {
                RecoverCleanup(account.Scope);
                archive.RecoverBulkWork(account.Scope);
                var record = account.Authorization;
                switch (record.Phase)
                {
                    case Connected { CaptureRetryAt: { } deadline } when deadline > CaptureNow:
                        var runtime = Runtime(account.Scope);
                        runtime.TelegramRetryAt = deadline;
                        runtime.Recovery = new VerifyCaptureClient(record.Generation, true);
                        ReportCaptureRetry(account.Scope, record.Generation, runtime);
                        break;
                    case Connected or Checking:
                        StartVerification(Runtime(account.Scope), account);
                        break;
                    case Interrupted { Problem.Kind: TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait }
                        when record.TelegramUser.HasValue && record.Registration.HasValue:
                        QueueStartupVerification(account, Runtime(account.Scope));
                        break;
                    case Revoking { Problem: null or { Kind: TelegramLoginProblem.Wait } }:
                        StartRevocation(Runtime(account.Scope), account);
                        break;
                    case Requesting:
                        Save(account, record with
                        {
                            Phase = new Interrupted(new TelegramAccountProblem(record.UnconfirmedLogin
                                ? TelegramLoginProblem.OutcomeUnknown : TelegramLoginProblem.FreshLoginRequired)),
                        });
                        break;
                }
            }
            _captureLoop = Task.Run(() => RunCaptureAsync(_captureStop.Token));
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        KeyValuePair<AccountArchive, AccountRuntime>[] runtimes;
        Exception? fenceError = null;
        lock (_state)
        {
            _stopping = true;
            runtimes = _accounts.ToArray();
            foreach (var (scope, _) in runtimes)
            {
                try { archive.FenceTelegramCapture(scope); }
                catch (Exception error)
                {
                    diagnostics?.TeardownFailed(DiagnosticPhase.SuspendBulkWork, error);
                    fenceError ??= error;
                }
            }
            foreach (var (_, runtime) in runtimes)
                runtime.CancelCapture();
        }

        await _captureStop.CancelAsync();
        try
        {
            if (_captureLoop is { } capture)
                await capture;
        }
        finally
        {
            try { await Task.WhenAll(runtimes.Select(item => StopAccountAsync(item.Key, item.Value))); }
            finally { _captureStop.Dispose(); }
        }
        if (fenceError is not null)
            ExceptionDispatchInfo.Throw(fenceError);
    }

    private async Task RunCaptureAsync(CancellationToken stopping)
    {
        try
        {
            long lastMaintenance = Stopwatch.GetTimestamp();
            bool maintenance = true;
            while (!stopping.IsCancellationRequested)
            {
                lock (_state)
                {
                    if (_stopping)
                        return;
                    ScheduleCaptureTurns(maintenance);
                }
                if (maintenance)
                    lastMaintenance = Stopwatch.GetTimestamp();
                await _captureWake.WaitAsync(CapturePollInterval, stopping);
                maintenance = Stopwatch.GetElapsedTime(lastMaintenance) >= CapturePollInterval;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private void ScheduleCaptureTurns(bool maintenance)
    {
        var accounts = _accounts.ToArray();
        int bulkSlots = 2 - accounts.Count(item => item.Value.Bulk is { IsCompleted: false });
        int first = accounts.Length == 0 ? 0 : _nextBulkAccount % accounts.Length;
        for (int offset = 0; offset < accounts.Length; offset++)
        {
            int index = (first + offset) % accounts.Length;
            var (scope, runtime) = accounts[index];
            var now = CaptureNow;
            if (maintenance)
                MaintainCleanup(scope, runtime);
            if (TryScheduleCaptureRecovery(scope, runtime, now) || runtime.TelegramRetryAt > now || runtime.Client is not ITelegramLiveSource source ||
                archive.ReadTelegramLivePlan(scope) is not { } plan || !plan.HasSelection && !plan.PolicyPending)
                continue;

            if (runtime.Pending is not { IsCompleted: false } && runtime.NextLiveTurn <= now && runtime.LiveRetryAt <= now)
            {
                runtime.NextLiveTurn = now.AddSeconds(2);
                var budget = CaptureBudget(runtime);
                Schedule(runtime, () => ReceiveLiveAsync(plan, source, runtime, budget));
            }

            if (bulkSlots <= 0 || !plan.HasSelection || runtime.BulkRetryAt > now ||
                runtime.Bulk is { IsCompleted: false } || runtime.Client is not { } client)
                continue;

            var bulkBudget = CaptureBudget(runtime);
            var turn = Task.Run(() => RunBulkTurnAsync(plan.Authority, client, runtime, bulkBudget));
            runtime.Bulk = turn;
            _ = turn.ContinueWith(completed =>
            {
                if (completed.Result)
                    WakeCapture();
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion |
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            bulkSlots--;
            _nextBulkAccount = index + 1;
        }
    }

    private void WakeCapture()
    {
        lock (_state)
            if (!_stopping && _captureWake.CurrentCount == 0)
                _captureWake.Release();
    }

    private async Task<bool> ReceiveLiveAsync(TelegramLivePlan plan, ITelegramLiveSource source, AccountRuntime runtime, TelegramRequestBudget budget)
    {
        lock (_state)
            if (!IsCurrentCapture(plan.Authority, runtime, budget) || runtime.TelegramRetryAt > CaptureNow)
                return false;
        var principal = AccessAdmission.ResolveRuntime(plan.Authority);
        int stream = NextLiveStream(plan, runtime);
        var phase = stream == 0 ? DiagnosticPhase.LiveCommon : DiagnosticPhase.LiveChannel;
        Guid operation;
        lock (_state)
            operation = runtime.CaptureFailures.Values.MaxBy(failure => failure.Last)?.Operation ?? Guid.NewGuid();
        try
        {
            bool contacted = false;
            if (stream == 0 && plan.HasSelection)
                contacted = await _capture.ReceiveAsync(principal, plan.Authority, source, operation, budget);
            else if (stream != 0)
                contacted = await _capture.ReceiveChannelAsync(principal, plan.Authority, source,
                    new TelegramPeer(TelegramPeerKind.Channel, plan.Channels[stream - 1]), operation, budget);
            if (contacted)
                CaptureContacted(plan.Authority, runtime, budget);
            if (plan.PolicyPending)
                archive.TryApplyTelegramPolicy(plan.Authority);
            if (plan.HasSelection && !plan.PolicyPending && source is ITelegramFolderSource folders)
                await RefreshFoldersAsync(plan.Authority, folders, runtime, budget);
            if (plan.HasSelection && runtime.NextReconciliationAt <= DateTimeOffset.UtcNow)
            {
                archive.ScheduleTelegramReconciliation(plan.Authority);
                runtime.NextReconciliationAt = DateTimeOffset.UtcNow.Add(ReconciliationInterval);
            }
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            CaptureAuthorizationLost(plan.Authority, runtime, budget, operation);
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            CaptureRequestHung(plan.Authority, runtime, budget, phase);
        }
        catch (OperationCanceledException) when (budget.Lifetime.IsCancellationRequested)
        {
        }
        catch (TelegramCaptureUnavailableException failure) when (stream != 0 && !failure.FloodWait &&
            failure.Kind == TelegramCaptureFailureKind.PeerAccess)
        {
            lock (_state)
            {
                if (IsCurrentCapture(plan.Authority, runtime, budget))
                {
                    runtime.ChannelRetryAt[plan.Channels[stream - 1]] = Max(failure.RetryAt, CaptureNow.AddMinutes(1));
                    ReportCaptureRetry(plan.Authority.Scope, plan.Authority.Generation, runtime);
                }
            }
        }
        catch (TelegramCaptureUnavailableException failure)
        {
            if (failure.FloodWait)
                DelayTelegram(plan.Authority, runtime, budget, failure.RetryAt, failure.Phase ?? phase);
            else
                RecordLiveFailure(plan.Authority, runtime, budget, failure.Phase ?? phase,
                    failure.Kind is TelegramCaptureFailureKind.LocalSession or TelegramCaptureFailureKind.ClientSessionWrite
                        ? DiagnosticOutcome.Io : DiagnosticOutcome.Transport,
                    failure.RetryAt, connectionFault: failure.Kind is TelegramCaptureFailureKind.ClientConnection or TelegramCaptureFailureKind.ClientSessionWrite);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DbException or
                                      CryptographicException or TimeoutException or System.Net.Sockets.SocketException)
        {
            RecordLiveFailure(plan.Authority, runtime, budget, phase, DiagnosticEntry.Classify(error), CaptureNow.AddSeconds(10),
                connectionFault: error is System.Net.Sockets.SocketException);
        }
        return true;
    }

    private int NextLiveStream(TelegramLivePlan plan, AccountRuntime runtime)
    {
        var now = CaptureNow;
        for (int offset = 0; offset <= plan.Channels.Count; offset++)
        {
            lock (_state)
            {
                int stream = runtime.NextLiveStream % (plan.Channels.Count + 1);
                runtime.NextLiveStream = stream + 1;
                if (stream == 0 || !runtime.ChannelRetryAt.TryGetValue(plan.Channels[stream - 1], out var retryAt))
                    return stream;
                if (retryAt <= now)
                {
                    runtime.ChannelRetryAt.Remove(plan.Channels[stream - 1]);
                    return stream;
                }
            }
        }
        return 0;
    }

    private async Task RefreshFoldersAsync(LiveCaptureAuthority authority, ITelegramFolderSource source, AccountRuntime runtime, TelegramRequestBudget budget)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_state)
            if (now < runtime.NextFolderAttempt || !IsCurrentCapture(authority, runtime, budget) || runtime.TelegramRetryAt > CaptureNow)
                return;
        bool publishing = true;
        try
        {
            await budget.RunAsync(() => source.RefreshFoldersAsync(now, page =>
            {
                lock (_state)
                    return publishing && IsCurrentCapture(authority, runtime, budget) && archive.TryPublishTelegramFolders(authority, page);
            }));
        }
        catch (TelegramCaptureUnavailableException failure) when (failure.FloodWait)
        {
            DelayTelegram(authority, runtime, budget, failure.RetryAt, failure.Phase ?? DiagnosticPhase.BulkCapture);
        }
        catch (Exception error) when (error is TelegramCaptureUnavailableException or InvalidDataException or DbException)
        {
            runtime.NextFolderAttempt = error is TelegramCaptureUnavailableException unavailable ? unavailable.RetryAt : now.AddSeconds(10);
        }
        finally
        {
            lock (_state)
                publishing = false;
        }
    }

    private async Task<bool> RunBulkTurnAsync(LiveCaptureAuthority authority, ITelegramAccountClient client, AccountRuntime runtime,
        TelegramRequestBudget budget)
    {
        var principal = AccessAdmission.ResolveRuntime(authority);
        try
        {
            if (!CanRunBulk(runtime))
                return false;
            if (client is ITelegramDetailSource details && await _details.ReceiveAsync(principal, authority, details, budget))
                return true;
            if (media is not null && client is ITelegramOriginalSource originals && CanRunMedia(runtime) &&
                await RunMediaTurnsAsync(media, principal, authority, client, originals, runtime, budget))
                return true;
            if (client is ITelegramHistorySource history && CanRunBulk(runtime) &&
                await ReceiveHistoryAsync(principal, authority, history, runtime, budget))
            {
                runtime.ForegroundTurns = 0;
                return true;
            }
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            CaptureAuthorizationLost(authority, runtime, budget, Guid.NewGuid());
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            CaptureRequestHung(authority, runtime, budget, DiagnosticPhase.BulkCapture);
        }
        catch (OperationCanceledException) when (budget.Lifetime.IsCancellationRequested)
        {
        }
        catch (TelegramCaptureUnavailableException failure)
        {
            if (failure.FloodWait)
                DelayTelegram(authority, runtime, budget, failure.RetryAt, failure.Phase ?? DiagnosticPhase.BulkCapture);
            else
                DelayBulk(runtime, failure.RetryAt);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DbException or CryptographicException)
        {
            DelayBulk(runtime, CaptureNow.AddSeconds(10));
        }
        return false;
    }

    private async Task<bool> RunMediaTurnsAsync(ArchiveMediaDownloader downloader, Principal principal,
        LiveCaptureAuthority authority, ITelegramAccountClient client, ITelegramOriginalSource source, AccountRuntime runtime,
        TelegramRequestBudget budget)
    {
        var active = new List<Task<bool>>(MediaTransferLimits.ConcurrentFiles);
        Task<bool>? recovery = null;
        bool progressed = false;
        try
        {
            FillSlots();
            while (active.Count > 0 || recovery is not null)
            {
                var turn = recovery is null ? await Task.WhenAny(active) : await Task.WhenAny(active.Append(recovery));
                bool completedRecovery = turn == recovery;
                if (completedRecovery)
                    recovery = null;
                else
                    active.Remove(turn);
                if (!await turn)
                    continue;

                progressed = true;
                if (!completedRecovery)
                    runtime.ForegroundTurns = Math.Min(runtime.ForegroundTurns + 1, ForegroundTurnLimit);
                if (!CanRunBulk(runtime))
                    continue;

                if (runtime.ForegroundTurns == ForegroundTurnLimit && recovery is null &&
                    client is ITelegramDetailSource or ITelegramHistorySource)
                {
                    runtime.ForegroundTurns = 0;
                    // Run the claim and page commit off the refill loop as well as the Telegram request.
                    recovery = Task.Run(RunRecoveryTurnAsync);
                }
                FillSlots();
            }
        }
        finally
        {
            await Task.WhenAll(recovery is null ? active : active.Append(recovery));
        }
        return progressed;

        async Task<bool> RunRecoveryTurnAsync()
        {
            try
            {
                bool recovered = client is ITelegramDetailSource details && CanRunBulk(runtime) &&
                    await _details.ReceiveAsync(principal, authority, details, budget);
                return client is ITelegramHistorySource history && CanRunBulk(runtime) &&
                    await ReceiveHistoryAsync(principal, authority, history, runtime, budget) || recovered;
            }
            catch (TelegramCaptureRequestTimeoutException)
            {
                CaptureRequestHung(authority, runtime, budget, DiagnosticPhase.BulkCapture);
                return false;
            }
        }

        void FillSlots()
        {
            while (active.Count < MediaTransferLimits.ConcurrentFiles && CanRunMedia(runtime) && _mediaSlots.Wait(0))
                active.Add(RunMediaTurnAsync(downloader, principal, authority, source, runtime, budget));
        }
    }

    private async Task<bool> RunMediaTurnAsync(ArchiveMediaDownloader downloader, Principal principal,
        LiveCaptureAuthority authority, ITelegramOriginalSource source, AccountRuntime runtime, TelegramRequestBudget budget)
    {
        try
        {
            var mediaBudget = budget with { BeforeRequest = () => AdmitMediaRequest(runtime, budget) };
            return CanRunMedia(runtime) && await downloader.DownloadAsync(principal, authority, source, mediaBudget,
                delay => DelayTelegram(authority, runtime, budget, delay.RetryAt, delay.Phase ?? DiagnosticPhase.FileReferenceRefresh));
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            CaptureRequestHung(authority, runtime, budget, DiagnosticPhase.FileRequest);
            return false;
        }
        catch (TelegramCaptureUnavailableException failure) when (failure.FloodWait)
        {
            if (failure.RetryScope == TelegramRetryScope.OriginalTransfer)
            {
                lock (_state)
                    if (IsCurrentCapture(authority, runtime, budget))
                    {
                        runtime.MediaRetryAt = Max(runtime.MediaRetryAt, failure.RetryAt);
                        ReportCaptureRetry(authority.Scope, authority.Generation, runtime);
                    }
            }
            else
                DelayTelegram(authority, runtime, budget, failure.RetryAt, failure.Phase ?? DiagnosticPhase.BulkCapture);
            return false;
        }
        finally
        {
            _mediaSlots.Release();
        }
    }

    private void AdmitMediaRequest(AccountRuntime runtime, TelegramRequestBudget budget)
    {
        lock (_state)
        {
            budget.Lifetime.ThrowIfCancellationRequested();
            var now = CaptureNow;
            if (runtime.TelegramRetryAt > now)
                throw new TelegramCaptureUnavailableException(runtime.TelegramRetryAt, floodWait: true,
                    phase: DiagnosticPhase.BulkCapture, retryScope: TelegramRetryScope.Account);
            if (runtime.MediaRetryAt > now)
                throw new TelegramCaptureUnavailableException(runtime.MediaRetryAt, floodWait: true,
                    phase: DiagnosticPhase.BulkCapture, retryScope: TelegramRetryScope.OriginalTransfer);
        }
    }

    private bool CanRunBulk(AccountRuntime runtime)
    {
        lock (_state)
            return CanRunBulkLocked(runtime);
    }

    private bool CanRunMedia(AccountRuntime runtime)
    {
        lock (_state)
            return CanRunBulkLocked(runtime) && runtime.MediaRetryAt <= CaptureNow;
    }

    private bool CanRunBulkLocked(AccountRuntime runtime) =>
        !_stopping && runtime.Recovery is null && runtime.TelegramRetryAt <= CaptureNow && runtime.BulkRetryAt <= CaptureNow;

    private void DelayBulk(AccountRuntime runtime, DateTimeOffset retryAt)
    {
        lock (_state)
            runtime.BulkRetryAt = Max(runtime.BulkRetryAt, retryAt);
    }

    private async Task<bool> ReceiveHistoryAsync(Principal principal, LiveCaptureAuthority authority, ITelegramHistorySource source, AccountRuntime runtime,
        TelegramRequestBudget budget)
    {
        if (AccessAdmission.InRuntime(principal, authority, () => archive.TryClaimTelegramHistory(authority)) is not { } work)
            return false;
        if (runtime.DiagnosticHistoryJob != work.Job || runtime.HistoryOperation == Guid.Empty)
        {
            runtime.DiagnosticHistoryJob = work.Job;
            runtime.HistoryOperation = Guid.NewGuid();
            runtime.HistoryAttempts = 0;
        }
        int attempt = ++runtime.HistoryAttempts;
        long started = Stopwatch.GetTimestamp();
        Record(DiagnosticLevel.Debug, DiagnosticEvent.WorkStarted);
        using var finished = new CancellationTokenSource();
        var renewal = archive.RenewBulkClaimUntilAsync(authority, work.Job, work.Attempt, finished.Token);

        try
        {
            var resume = archive.ReadLiveResume(authority.Scope);
            var page = await budget.ReadAsync(() => source.ReadHistoryAsync(work.Request, resume.ProtectedPeers));
            if (AccessAdmission.InRuntime(principal, authority, () => archive.TryCommitTelegramHistory(work, page)))
            {
                Record(DiagnosticLevel.Debug, page.NextBefore == 0 ? DiagnosticEvent.WorkCompleted : DiagnosticEvent.WorkCheckpointed,
                    DiagnosticOutcome.Complete, page.Inputs.Length);
                runtime.HistoryAttempts = 0;
                if (page.NextBefore == 0)
                    runtime.HistoryOperation = Guid.Empty;
            }
            else
            {
                Record(DiagnosticLevel.Warn, DiagnosticEvent.WorkFailed, DiagnosticOutcome.InvalidState);
            }
        }
        catch (TelegramCaptureUnavailableException delay)
        {
            if (delay.FloodWait)
                DelayTelegram(authority, runtime, budget, delay.RetryAt, delay.Phase ?? DiagnosticPhase.History);
            archive.RetryTelegramHistory(work, delay.RetryAt,
                delay.FloodWait ? ArchiveJobCondition.Telegram : ArchiveJobCondition.Offline);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.WorkRetry,
                delay.FloodWait ? DiagnosticOutcome.Backoff : DiagnosticOutcome.Transport);
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            archive.RetryTelegramHistory(work, DateTimeOffset.UtcNow, ArchiveJobCondition.Authorization);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.WorkFailed, DiagnosticOutcome.AccessDenied);
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or DbException or CryptographicException)
        {
            archive.RetryTelegramHistory(work, DateTimeOffset.UtcNow);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.WorkRetry, DiagnosticEntry.Classify(error));
        }
        finally
        {
            await finished.CancelAsync();
            await renewal;
        }
        return true;

        void Record(DiagnosticLevel level, DiagnosticEvent step, DiagnosticOutcome? outcome = null, int? count = null) =>
            diagnostics?.Write(new(level, DiagnosticComponent.ArchiveWork, step, runtime.HistoryOperation,
                Outcome: outcome, Count: count, Attempt: attempt, ElapsedMs: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private async Task StopAccountAsync(AccountArchive scope, AccountRuntime runtime)
    {
        try
        {
            try
            {
                archive.SuspendBulkWork(scope);
                lock (_state)
                {
                    FlushCaptureFailures(runtime, DiagnosticEvent.TelegramRetry);
                    liveness?.RecordRetry(scope, Read(scope).Authorization.Generation, null);
                }
            }
            catch (Exception error)
            {
                diagnostics?.TeardownFailed(DiagnosticPhase.SuspendBulkWork, error);
                throw;
            }
            finally
            {
                var commands = Task.WhenAll(DrainCommandAsync(runtime.Pending), DrainCommandAsync(runtime.Bulk));
                try { await commands.WaitAsync(StopDrainTimeout); }
                catch (TimeoutException) when (!commands.IsCompleted)
                {
                    lock (_state)
                        runtime.StopDrainExpired = true;
                    TelegramRequestBudget.Observe(commands);
                    diagnostics?.TeardownFailed(DiagnosticPhase.DrainAccountWork, new TimeoutException());
                }
                catch (Exception error)
                {
                    diagnostics?.TeardownFailed(DiagnosticPhase.DrainAccountWork, error);
                    throw;
                }
            }
        }
        finally
        {
            try { await runtime.RetireAsync(); }
            catch (Exception error)
            {
                diagnostics?.TeardownFailed(DiagnosticPhase.DisposeTelegramClient, error);
                throw;
            }
        }
    }

    private Task<TelegramAccountSnapshot> StartVerification(AccountRuntime runtime, TelegramAccountSnapshot current)
    {
        var started = Save(current, current.Authorization with { Phase = new Checking() });
        return Start(runtime, started, Request.Verify, current.Authorization.Phase);
    }

    private Task<TelegramAccountSnapshot> StartRevocation(AccountRuntime runtime, TelegramAccountSnapshot current)
    {
        var auth = current.Authorization;
        var retryAt = Max(runtime.TelegramRetryAt, RetryAt(auth.Phase));
        bool identityMismatch = IsMismatchRevocation(auth.Phase);
        bool replaceClient = runtime.Recovery is VerifyCaptureClient or PendingRevocation { ReplaceClient: true };
        if (retryAt > CaptureNow)
            return Task.FromResult(DeferRevocation(runtime, current, retryAt, identityMismatch, replaceClient));

        var phase = new Revoking(identityMismatch ? new(TelegramLoginProblem.IdentityMismatch) : null);
        var started = Save(current, auth with { Attempt = null, Phase = phase });
        runtime.Recovery = null;
        runtime.CancelCapture();
        var predecessor = runtime.Pending;
        var bulk = runtime.Bulk;
        return Schedule(runtime, async () =>
        {
            await Task.WhenAll(DrainCommandAsync(predecessor), DrainCommandAsync(bulk));
            if (replaceClient)
                await RetireCaptureClientAsync(runtime);

            TelegramAccountSnapshot pending;
            lock (_state)
            {
                pending = Read(started.Scope);
                if (_stopping || pending.Authorization.Generation != started.Authorization.Generation)
                    return pending;
            }
            return await RevokeAsync(runtime, pending);
        });
    }

    private TelegramAccountSnapshot DeferRevocation(AccountRuntime runtime, TelegramAccountSnapshot current, DateTimeOffset retryAt,
        bool identityMismatch, bool replaceClient)
    {
        retryAt = RoundUpDeadline(retryAt);
        var phase = new Revoking(new(TelegramLoginProblem.Wait, retryAt), identityMismatch);
        var auth = current.Authorization;
        var waiting = auth.Phase == phase ? current : Save(current, auth with { Attempt = null, Phase = phase });
        runtime.TelegramRetryAt = retryAt;
        runtime.Recovery = new PendingRevocation(auth.Generation, replaceClient);
        runtime.CancelCapture();
        return waiting;
    }

    private static bool IsMismatchRevocation(TelegramAccountPhase phase) =>
        phase is Revoking { IdentityMismatch: true } or Revoking { Problem.Kind: TelegramLoginProblem.IdentityMismatch };

    private static async Task DrainCommandAsync(Task? pending)
    {
        if (pending is null)
            return;
        try { await pending; }
        catch (Exception error) when (error is DbException or
                                      TelegramDiscoveryUnavailableException or TelegramAccountConflictException)
        {
            // The prior command observed its own failure. Continue draining or running the next durable command.
        }
    }

    private Task<TelegramAccountSnapshot> Start(AccountRuntime runtime, TelegramAccountSnapshot started,
        Request request, TelegramAccountPhase previous, string? input = null, bool fresh = false) =>
        Schedule(runtime, async () =>
        {
            Guid operation = Guid.NewGuid();
            long startedAt = Stopwatch.GetTimestamp();
            diagnostics?.Write(new(DiagnosticLevel.Debug, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramConnecting, operation));
            TelegramLoginReply reply;
            if (fresh)
                await runtime.RetireAsync(clearPhone: false);
            if (MountClient(runtime, started, fresh) is not { } client)
                reply = new TelegramLoginReply.Failed(request == Request.Verify && started.Authorization.TelegramUser.HasValue
                    ? TelegramLoginProblem.ServiceUnavailable : TelegramLoginProblem.FreshLoginRequired);
            else
            {
                try
                {
                    reply = await (request switch
                    {
                        Request.Send => client.SendCodeAsync(input!),
                        Request.Code => client.SubmitCodeAsync(input!),
                        Request.Password => client.SubmitPasswordAsync(input!),
                        Request.Resend => client.ResendCodeAsync(),
                        Request.Verify => new TelegramRequestBudget(_requestTimeout, _captureClock, CancellationToken.None).ReadAsync(client.VerifyAsync),
                        _ => throw new InvalidOperationException("Unknown Telegram authorization request."),
                    });
                }
                catch (TelegramCaptureRequestTimeoutException)
                {
                    // Disconnect can already own the durable phase. Retire before its predecessor wait completes.
                    await RetireCaptureClientAsync(runtime);
                    reply = new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable);
                }
            }

            if (reply is TelegramLoginReply.Failed { Problem: TelegramLoginProblem.Wait, RetryAt: { } retryAt } wait)
                reply = wait with { RetryAt = RoundUpDeadline(retryAt) };
            var completed = Finish(runtime, started, request, previous, reply);
            if (request == Request.Verify)
            {
                lock (_state)
                    if (!_stopping && completed.Authorization.Generation == started.Authorization.Generation)
                        QueueStartupVerification(completed, runtime);
            }
            if (completed.Authorization.Phase is Connected)
                diagnostics?.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramConnected,
                    operation, Outcome: DiagnosticOutcome.Complete, ElapsedMs: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds));
            if (completed.Authorization.Phase is Revoking { Problem.Kind: TelegramLoginProblem.IdentityMismatch })
                return await RevokeAsync(runtime, completed);
            if (completed.Authorization.Phase is Connected or Interrupted { Problem.Kind: not TelegramLoginProblem.Wait })
                runtime.Phone = null;
            return completed;
        });

    private static Task<T> Schedule<T>(AccountRuntime runtime, Func<Task<T>> execute)
    {
        var pending = Task.Run(execute);
        runtime.Pending = pending;
        return pending;
    }

    private TelegramAccountSnapshot Finish(AccountRuntime runtime, TelegramAccountSnapshot started, Request request,
        TelegramAccountPhase previous, TelegramLoginReply reply)
    {
        lock (_state)
        {
            var current = Read(started.Scope);
            var record = current.Authorization;
            if (runtime.StopDrainExpired || record.Generation != started.Authorization.Generation)
                return current;

            bool unconfirmed = reply switch
            {
                TelegramLoginReply.Authorized => false,
                TelegramLoginReply.Failed { Problem: TelegramLoginProblem.OutcomeUnknown } => true,
                _ => request == Request.Verify && record.UnconfirmedLogin,
            };
            if (record.Revision != started.Authorization.Revision)
                return record.Phase is Revoking ? Save(current, record with { UnconfirmedLogin = unconfirmed }) : current;

            if (reply is TelegramLoginReply.Authorized success)
            {
                bool mismatch = record.TelegramUser is { } expected && expected != success.TelegramUserId;
                return Save(current, mismatch
                    ? record with { Attempt = null, UnconfirmedLogin = false, Phase = new Revoking(new(TelegramLoginProblem.IdentityMismatch)) }
                    : record with { TelegramUser = success.TelegramUserId, UnconfirmedLogin = false, Phase = new Connected(record.WasPaused) });
            }

            if (request == Request.Verify && runtime.Client is not null && unconfirmed &&
                reply is TelegramLoginReply.Failed { Problem: TelegramLoginProblem.FreshLoginRequired })
                reply = new TelegramLoginReply.Failed(TelegramLoginProblem.OutcomeUnknown);
            return Save(current, record with { Phase = NextPhase(previous, reply), UnconfirmedLogin = unconfirmed });
        }
    }

    private async Task<TelegramAccountSnapshot> RevokeAsync(AccountRuntime runtime, TelegramAccountSnapshot pending)
    {
        var generation = pending.Authorization.Generation;
        CancellationToken stopping;
        lock (_state)
        {
            pending = Read(pending.Scope);
            if (_stopping || pending.Authorization.Generation != generation || pending.Authorization.Phase is not Revoking)
                return pending;
            var deadline = Max(runtime.TelegramRetryAt, RetryAt(pending.Authorization.Phase));
            if (deadline > CaptureNow)
                return DeferRevocation(runtime, pending, deadline, IsMismatchRevocation(pending.Authorization.Phase),
                    replaceClient: runtime.Recovery is PendingRevocation { ReplaceClient: true });

            // Persist uncertainty before sending logout, including if the worker exits while the reply is in flight.
            var unconfirmed = new Revoking(new(TelegramLoginProblem.RevocationUnconfirmed), IsMismatchRevocation(pending.Authorization.Phase));
            if (pending.Authorization.Phase != unconfirmed)
                pending = Save(pending, pending.Authorization with { Phase = unconfirmed });
            stopping = _captureStop.Token;
        }
        var record = pending.Authorization;
        var client = MountClient(runtime, pending);
        TelegramLoginReply reply;
        var budget = new TelegramRequestBudget(_requestTimeout, _captureClock, stopping);
        try
        {
            reply = client is null ? new TelegramLoginReply.Failed(TelegramLoginProblem.RevocationUnconfirmed)
                : await budget.ReadAsync(() => client.RevokeAsync(record.UnconfirmedLogin));
        }
        catch (Exception error) when (error is TelegramCaptureRequestTimeoutException ||
                                      error is OperationCanceledException && stopping.IsCancellationRequested)
        {
            await RetireCaptureClientAsync(runtime);
            reply = new TelegramLoginReply.Failed(TelegramLoginProblem.RevocationUnconfirmed);
        }
        TelegramAccountSnapshot completed;
        lock (_state)
        {
            var current = Read(pending.Scope);
            if (runtime.StopDrainExpired || current.Authorization.Generation != generation || current.Authorization.Revision != record.Revision)
                return current;
            if (reply is TelegramLoginReply.Revoked)
            {
                TelegramAccountPhase phase = IsMismatchRevocation(record.Phase)
                    ? new Interrupted(new(TelegramLoginProblem.FreshLoginRequired)) : new Disconnected();
                completed = Save(pending, record with { Registration = null, UnconfirmedLogin = false, Phase = phase });
            }
            else if (reply is TelegramLoginReply.Failed { Problem: TelegramLoginProblem.Wait, RetryAt: { } retryAt })
            {
                completed = DeferRevocation(runtime, pending, Max(runtime.TelegramRetryAt, retryAt), IsMismatchRevocation(record.Phase),
                    replaceClient: false);
            }
            else
            {
                completed = current;
            }
        }

        if (reply is TelegramLoginReply.Revoked)
        {
            try { await runtime.RetireAsync(); }
            finally
            {
                if (record.Registration is { } revision)
                    deleteRevokedSession?.Invoke(new TelegramSessionOwner(archive.Identity, pending.Scope, revision, record.Generation));
            }
        }
        return completed;
    }

    private ITelegramAccountClient? MountClient(AccountRuntime runtime, TelegramAccountSnapshot account, bool fresh = false)
    {
        if (runtime.Client is not null)
            return runtime.Client;
        if (account.Authorization.Registration is not { } registration)
            return null;

        try
        {
            var client = mount(new TelegramSessionOwner(archive.Identity, account.Scope, registration,
                account.Authorization.Generation), !fresh);
            runtime.AttachClient(client);
            return client;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static TelegramAccountPhase NextPhase(TelegramAccountPhase previous, TelegramLoginReply reply) => reply switch
    {
        TelegramLoginReply.Code code => new Code(code.Prompt),
        TelegramLoginReply.Password => new Password(),
        TelegramLoginReply.Failed { Problem: TelegramLoginProblem.InvalidCode or TelegramLoginProblem.CodeExpired or TelegramLoginProblem.Wait } failure
            when previous is Code code => code with { Problem = new(failure.Problem, failure.RetryAt) },
        TelegramLoginReply.Failed { Problem: TelegramLoginProblem.WrongPassword or TelegramLoginProblem.Wait } failure
            when previous is Password => new Password(new(failure.Problem, failure.RetryAt)),
        TelegramLoginReply.Failed failure => new Interrupted(new(failure.Problem, failure.RetryAt)),
        _ => new Interrupted(new(TelegramLoginProblem.OutcomeUnknown)),
    };

    private static DateTimeOffset RetryAt(TelegramAccountPhase phase) => phase is Connected { CaptureRetryAt: { } captureRetryAt }
        ? captureRetryAt : (phase switch
    {
        Code code => code.Problem, Password password => password.Problem,
        Interrupted interrupted => interrupted.Problem, Revoking revoking => revoking.Problem, _ => null,
    })?.RetryAt ?? DateTimeOffset.MinValue;

    private static DateTimeOffset RoundUpDeadline(DateTimeOffset value)
    {
        var seconds = DateTimeOffset.FromUnixTimeSeconds(value.ToUnixTimeSeconds());
        return seconds < value ? seconds.AddSeconds(1) : seconds;
    }

    private TelegramAccountSnapshot Read(AccountArchive scope) =>
        archive.ReadTelegramAccount(scope)
        ?? throw new KeyNotFoundException("The Telegram account was not found.");

    private TelegramAccountSnapshot Save(TelegramAccountSnapshot expected, TelegramAccountAuthorization next) =>
        archive.TrySaveTelegramAuthorization(expected, next) ?? throw new TelegramAccountConflictException();

    private AccountRuntime Runtime(AccountArchive scope)
    {
        if (_stopping)
            throw new TelegramAccountConflictException();
        if (!_accounts.TryGetValue(scope, out var runtime))
            _accounts.Add(scope, runtime = new AccountRuntime());
        return runtime;
    }

    private static void RequireIdle(AccountRuntime runtime)
    {
        if (runtime.Pending is { IsCompleted: false } || runtime.Bulk is { IsCompleted: false })
            throw new TelegramAccountConflictException();
    }

    private enum Request { Send, Code, Password, Resend, Verify }

    private TelegramRequestBudget CaptureBudget(AccountRuntime runtime) => new(_requestTimeout, _captureClock, runtime.ClientLifetime);

    private sealed class AccountRuntime
    {
        private CancellationTokenSource? _clientLifetime;
        internal ITelegramAccountClient? Client { get; private set; }
        internal CancellationToken ClientLifetime => _clientLifetime?.Token ?? default;
        internal bool StopDrainExpired { get; set; }
        internal Task? Pending { get; set; }
        internal Task? OwnMessagePreview { get; set; }
        internal DateTimeOffset? OwnMessagePreviewRetryAt { get; set; }
        internal OwnMessageCleanup? CleanupRecovery { get; set; }
        internal Task? Bulk { get; set; }
        internal string? Phone { get; set; }
        internal DateTimeOffset LiveRetryAt { get; set; }
        internal DateTimeOffset BulkRetryAt { get; set; }
        internal DateTimeOffset TelegramRetryAt { get; set; }
        internal DateTimeOffset MediaRetryAt { get; set; }
        internal Dictionary<long, DateTimeOffset> ChannelRetryAt { get; } = [];
        internal CaptureRecovery? Recovery { get; set; }
        internal Dictionary<(DiagnosticPhase Phase, DiagnosticOutcome Outcome), CaptureFailureSeries> CaptureFailures { get; } = [];
        internal int ConnectionFaults { get; set; }
        internal DateTimeOffset NextLiveTurn { get; set; }
        internal DateTimeOffset NextFolderAttempt { get; set; }
        internal DateTimeOffset NextReconciliationAt { get; set; } = DateTimeOffset.UtcNow.Add(ReconciliationInterval);
        internal int NextLiveStream { get; set; }
        internal int ForegroundTurns { get; set; }
        internal long DiagnosticHistoryJob { get; set; }
        internal Guid HistoryOperation { get; set; }
        internal int HistoryAttempts { get; set; }

        internal void AttachClient(ITelegramAccountClient client)
        {
            Client = client;
            _clientLifetime = new CancellationTokenSource();
        }

        internal void CancelCapture() => _clientLifetime?.Cancel();

        internal async ValueTask RetireAsync(bool clearPhone = true)
        {
            if (clearPhone)
                Phone = null;
            OwnMessagePreviewRetryAt = null;
            if (Client is { } client)
            {
                var lifetime = _clientLifetime;
                Client = null;
                _clientLifetime = null;
                lifetime?.Cancel();
                var disposal = Task.Run(async () => await client.DisposeAsync());
                try { await disposal.WaitAsync(ClientDisposeTimeout); }
                catch (TimeoutException)
                {
                    TelegramRequestBudget.Observe(disposal);
                    throw;
                }
                finally
                {
                    // Complete any atomic protected-session write before another client can use this session.
                    client.FenceSession();
                    lifetime?.Dispose();
                }
            }
        }
    }
}
