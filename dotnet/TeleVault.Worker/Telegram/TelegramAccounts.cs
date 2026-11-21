using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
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

internal sealed class TelegramAccountConflictException() : InvalidOperationException(
    "This command is unavailable in the current Telegram account state.");

/// <summary>Owns account commands and one client per authorization generation for the mounted archive.</summary>
internal sealed class TelegramAccounts(SqliteArchiveMetadata archive,
    Func<TelegramSessionOwner, bool, ITelegramAccountClient> mount,
    Action<TelegramSessionOwner>? deleteRevokedSession = null, ArchiveMediaDownloader? media = null) : IHostedService
{
    private readonly Lock _state = new();
    private readonly Dictionary<AccountArchive, AccountRuntime> _accounts = [];
    private readonly CancellationTokenSource _captureStop = new();
    private readonly TelegramLiveCapture _capture = new(archive);
    private static readonly TimeSpan ReconciliationInterval = TimeSpan.FromMinutes(5);
    private Task? _captureLoop;
    private bool _stopping;

    internal Task<TelegramAccountSnapshot> BeginAsync(AccountArchive scope, string phone)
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
            runtime.Phone = phone;
            return Start(runtime, started, Request.Send, current.Authorization.Phase, phone, fresh: true);
        }
    }

    internal Task<TelegramAccountSnapshot> AdvanceAsync(AccountArchive scope, Guid attempt, TelegramLoginAction action)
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

    internal Task<TelegramAccountSnapshot> ControlAsync(AccountArchive scope, TelegramAccountControl control)
    {
        lock (_state)
        {
            var current = Read(scope);
            var runtime = Runtime(scope);
            var phase = current.Authorization.Phase;
            switch (control, phase)
            {
                case (TelegramAccountControl.Pause or TelegramAccountControl.Resume, Connected):
                    bool paused = control == TelegramAccountControl.Pause;
                    return Task.FromResult(Save(current, current.Authorization with { WasPaused = paused, Phase = new Connected(paused) }));
                case (TelegramAccountControl.Disconnect, Interrupted { Problem.Kind: TelegramLoginProblem.FreshLoginRequired })
                    when current.Authorization.Registration is null:
                    return Task.FromResult(Save(current, current.Authorization with { Phase = new Disconnected() }));
                case (TelegramAccountControl.Disconnect, Connected or Checking or Interrupted):
                    return StartRevocation(runtime, current);
                case (TelegramAccountControl.RetryRevocation, Revoking { Problem: not null }) when RetryAt(phase) <= DateTimeOffset.UtcNow:
                    RequireIdle(runtime);
                    return StartRevocation(runtime, current);
                case (TelegramAccountControl.RetryVerification, Interrupted { Problem.Kind:
                    TelegramLoginProblem.OutcomeUnknown or TelegramLoginProblem.ServiceUnavailable or TelegramLoginProblem.Wait })
                    when RetryAt(phase) <= DateTimeOffset.UtcNow:
                    RequireIdle(runtime);
                    return StartVerification(runtime, current);
                default:
                    throw new TelegramAccountConflictException();
            }
        }
    }

    internal Task<bool> DiscoverAsync(AccountArchive scope, bool restart, Func<Func<bool>, bool>? admit = null)
    {
        lock (_state)
        {
            var account = Read(scope);
            var runtime = Runtime(scope);
            RequireIdle(runtime);
            if (account.Authorization.Phase is not Connected { Paused: false } ||
                archive.ReadTelegramLivePlan(scope) is not { Authority: { } authority } || authority.Generation != account.Authorization.Generation)
                throw new TelegramAccountConflictException();

            return Schedule(runtime, async () =>
            {
                var client = MountClient(runtime, account) ?? throw new TelegramDiscoveryUnavailableException();
                return await client.DiscoverAsync(restart, chats => admit is null
                    ? archive.TryPublishTelegramDiscovery(authority, chats)
                    : admit(() => archive.TryPublishTelegramDiscovery(authority, chats)));
            });
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_state)
        {
            foreach (long workspace in archive.ReadTelegramWorkspaces())
            foreach (var account in archive.ReadTelegramSetup(workspace).Accounts)
            {
                var record = account.Authorization;
                switch (record.Phase)
                {
                    case Connected or Checking:
                        StartVerification(Runtime(account.Scope), account);
                        break;
                    case Revoking { Problem: null }:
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
        AccountRuntime[] runtimes;
        lock (_state)
        {
            _stopping = true;
            runtimes = _accounts.Values.ToArray();
        }

        await _captureStop.CancelAsync();
        try
        {
            if (_captureLoop is { } capture)
                await capture;
        }
        finally
        {
            _captureStop.Dispose();
            await Task.WhenAll(runtimes.Select(StopAccountAsync));
        }
    }

    private async Task RunCaptureAsync(CancellationToken stopping)
    {
        using var cadence = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await cadence.WaitForNextTickAsync(stopping))
            {
                lock (_state)
                {
                    if (_stopping)
                        return;
                    foreach (var (scope, runtime) in _accounts)
                    {
                        if (runtime.Pending is { IsCompleted: false } || runtime.LiveRetryAt > DateTimeOffset.UtcNow ||
                            runtime.Client is not ITelegramLiveSource source ||
                            archive.ReadTelegramLivePlan(scope) is not { } plan || !plan.HasSelection && !plan.PolicyPending)
                            continue;

                        int stream = runtime.NextLiveStream % (plan.Channels.Count + 1);
                        bool historyTurn = ++runtime.CaptureTurns == 5;
                        if (historyTurn)
                            runtime.CaptureTurns = 0;
                        Schedule(runtime, async () =>
                        {
                            try
                            {
                                if (historyTurn && plan.HasSelection && runtime.Client is ITelegramHistorySource history &&
                                    await ReceiveHistoryAsync(plan.Authority, history, runtime))
                                    return true;

                                runtime.NextLiveStream = stream + 1;
                                if (stream != 0)
                                    await _capture.ReceiveChannelAsync(plan.Authority, source,
                                        new TelegramPeer(TelegramPeerKind.Channel, plan.Channels[stream - 1]));
                                else if (plan.HasSelection)
                                    await _capture.ReceiveAsync(plan.Authority, source);
                                if (plan.PolicyPending)
                                    archive.TryApplyTelegramPolicy(plan.Authority);
                                if (plan.HasSelection && runtime.NextReconciliationAt <= DateTimeOffset.UtcNow)
                                {
                                    archive.ScheduleTelegramReconciliation(plan.Authority);
                                    runtime.NextReconciliationAt = DateTimeOffset.UtcNow.Add(ReconciliationInterval);
                                }
                                if (plan.HasSelection && media is not null && runtime.Client is ITelegramOriginalSource originals)
                                    await media.DownloadAsync(plan.Authority, originals);
                            }
                            catch (TelegramCaptureUnavailableException failure)
                            {
                                runtime.LiveRetryAt = failure.RetryAt;
                                archive.MarkTelegramCaptureInterrupted(plan.Authority);
                            }
                            catch (TelegramSourceAuthorizationLostException)
                            {
                                await RequireFreshLoginAsync(plan.Authority, runtime);
                            }
                            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                SqliteException or CryptographicException)
                            {
                                runtime.LiveRetryAt = DateTimeOffset.UtcNow.AddSeconds(10);
                                archive.MarkTelegramCaptureInterrupted(plan.Authority);
                            }
                            return true;
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> ReceiveHistoryAsync(LiveCaptureAuthority authority, ITelegramHistorySource source, AccountRuntime runtime)
    {
        if (archive.TryClaimTelegramHistory(authority) is not { } work)
            return false;
        using var finished = new CancellationTokenSource();
        var renewal = archive.RenewBulkClaimUntilAsync(authority, work.Job, work.Attempt, finished.Token);

        try
        {
            var resume = archive.ReadLiveResume(authority.Scope);
            var page = await source.ReadHistoryAsync(work.Request, resume.ProtectedPeers);
            archive.TryCommitTelegramHistory(work, page);
        }
        catch (TelegramCaptureUnavailableException delay)
        {
            if (delay.FloodWait)
                runtime.LiveRetryAt = delay.RetryAt;
            archive.RetryTelegramHistory(work, delay.RetryAt,
                delay.FloodWait ? ArchiveJobCondition.Telegram : ArchiveJobCondition.Offline);
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            archive.RetryTelegramHistory(work, DateTimeOffset.UtcNow, ArchiveJobCondition.Authorization);
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or SqliteException or CryptographicException)
        {
            archive.RetryTelegramHistory(work, DateTimeOffset.UtcNow);
        }
        finally
        {
            await finished.CancelAsync();
            await renewal;
        }
        return true;
    }

    private async Task RequireFreshLoginAsync(LiveCaptureAuthority authority, AccountRuntime runtime)
    {
        lock (_state)
        {
            var account = Read(authority.Scope);
            var record = account.Authorization;
            if (record.Generation != authority.Generation || record.Phase is not Connected)
                return;

            Save(account, record with
            {
                Attempt = null, Registration = null, UnconfirmedLogin = false,
                Phase = new Interrupted(new(TelegramLoginProblem.FreshLoginRequired)),
            });
        }
        await runtime.RetireAsync();
    }

    private static async Task StopAccountAsync(AccountRuntime runtime)
    {
        try
        {
            await DrainCommandAsync(runtime.Pending);
        }
        finally
        {
            await runtime.RetireAsync();
        }
    }

    private Task<TelegramAccountSnapshot> StartVerification(AccountRuntime runtime, TelegramAccountSnapshot current)
    {
        var started = Save(current, current.Authorization with { Phase = new Checking() });
        return Start(runtime, started, Request.Verify, current.Authorization.Phase);
    }

    private Task<TelegramAccountSnapshot> StartRevocation(AccountRuntime runtime, TelegramAccountSnapshot current)
    {
        var problem = current.Authorization.Phase is Revoking { Problem.Kind: TelegramLoginProblem.IdentityMismatch } mismatch
            ? mismatch.Problem : null;
        var started = Save(current, current.Authorization with { Attempt = null, Phase = new Revoking(problem) });
        var predecessor = runtime.Pending;
        return Schedule(runtime, async () =>
        {
            await DrainCommandAsync(predecessor);

            TelegramAccountSnapshot pending;
            lock (_state)
                pending = Read(started.Scope);
            return await RevokeAsync(runtime, pending);
        });
    }

    private static async Task DrainCommandAsync(Task? pending)
    {
        if (pending is null)
            return;
        try { await pending; }
        catch (Exception error) when (error is SqliteException or
                                      TelegramDiscoveryUnavailableException or TelegramAccountConflictException)
        {
            // The prior command observed its own failure. Continue draining or running the next durable command.
        }
    }

    private Task<TelegramAccountSnapshot> Start(AccountRuntime runtime, TelegramAccountSnapshot started,
        Request request, TelegramAccountPhase previous, string? input = null, bool fresh = false) =>
        Schedule(runtime, async () =>
        {
            TelegramLoginReply reply;
            if (fresh)
                await runtime.RetireAsync(clearPhone: false);
            if (MountClient(runtime, started, fresh) is not { } client)
                reply = new TelegramLoginReply.Failed(TelegramLoginProblem.FreshLoginRequired);
            else
                reply = await (request switch
                {
                    Request.Send => client.SendCodeAsync(input!),
                    Request.Code => client.SubmitCodeAsync(input!),
                    Request.Password => client.SubmitPasswordAsync(input!),
                    Request.Resend => client.ResendCodeAsync(),
                    Request.Verify => client.VerifyAsync(),
                    _ => throw new InvalidOperationException("Unknown Telegram authorization request."),
                });

            var completed = Finish(started, request, previous, reply, clientMounted: runtime.Client is not null);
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

    private TelegramAccountSnapshot Finish(TelegramAccountSnapshot started, Request request, TelegramAccountPhase previous,
        TelegramLoginReply reply, bool clientMounted)
    {
        lock (_state)
        {
            var current = Read(started.Scope);
            var record = current.Authorization;
            if (record.Generation != started.Authorization.Generation)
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
                bool mismatch = record.TelegramUser is { } expected && expected != success.TelegramUserId ||
                    archive.ReadTelegramSetup(current.Scope.WorkspaceId).Accounts.Any(other =>
                        other.Scope != current.Scope && other.Authorization.TelegramUser == success.TelegramUserId);
                return Save(current, mismatch
                    ? record with { Attempt = null, UnconfirmedLogin = false, Phase = new Revoking(new(TelegramLoginProblem.IdentityMismatch)) }
                    : record with { TelegramUser = success.TelegramUserId, UnconfirmedLogin = false, Phase = new Connected(record.WasPaused) });
            }

            if (request == Request.Verify && clientMounted && unconfirmed &&
                reply is TelegramLoginReply.Failed { Problem: TelegramLoginProblem.FreshLoginRequired })
                reply = new TelegramLoginReply.Failed(TelegramLoginProblem.OutcomeUnknown);
            return Save(current, record with { Phase = NextPhase(previous, reply), UnconfirmedLogin = unconfirmed });
        }
    }

    private async Task<TelegramAccountSnapshot> RevokeAsync(AccountRuntime runtime, TelegramAccountSnapshot pending)
    {
        var record = pending.Authorization;
        var client = MountClient(runtime, pending);
        var reply = client is null ? new TelegramLoginReply.Failed(TelegramLoginProblem.RevocationUnconfirmed)
            : await client.RevokeAsync(record.UnconfirmedLogin);
        TelegramAccountSnapshot completed;
        lock (_state)
        {
            if (reply is TelegramLoginReply.Revoked)
            {
                TelegramAccountPhase phase = record.Phase is Revoking { Problem.Kind: TelegramLoginProblem.IdentityMismatch }
                    ? new Interrupted(new(TelegramLoginProblem.FreshLoginRequired)) : new Disconnected();
                completed = Save(pending, record with { Registration = null, UnconfirmedLogin = false, Phase = phase });
            }
            else
            {
                var problem = reply is TelegramLoginReply.Failed { Problem: TelegramLoginProblem.Wait } wait
                    ? new TelegramAccountProblem(wait.Problem, wait.RetryAt) : new(TelegramLoginProblem.RevocationUnconfirmed);
                completed = Save(pending, record with { Phase = new Revoking(problem) });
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
            return runtime.Client = mount(new TelegramSessionOwner(archive.Identity, account.Scope, registration,
                account.Authorization.Generation), !fresh);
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

    private static DateTimeOffset RetryAt(TelegramAccountPhase phase) => (phase switch
    {
        Code code => code.Problem, Password password => password.Problem,
        Interrupted interrupted => interrupted.Problem, Revoking revoking => revoking.Problem, _ => null,
    })?.RetryAt ?? DateTimeOffset.MinValue;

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
        if (runtime.Pending is { IsCompleted: false })
            throw new TelegramAccountConflictException();
    }

    private enum Request { Send, Code, Password, Resend, Verify }

    private sealed class AccountRuntime
    {
        internal ITelegramAccountClient? Client { get; set; }
        internal Task? Pending { get; set; }
        internal string? Phone { get; set; }
        internal DateTimeOffset LiveRetryAt { get; set; }
        internal DateTimeOffset NextReconciliationAt { get; set; } = DateTimeOffset.UtcNow.Add(ReconciliationInterval);
        internal int NextLiveStream { get; set; }
        internal int CaptureTurns { get; set; }

        internal async ValueTask RetireAsync(bool clearPhone = true)
        {
            if (clearPhone)
                Phone = null;
            if (Client is { } client)
            {
                Client = null;
                await client.DisposeAsync();
            }
        }
    }
}
