using TeleVault.Application;
using TeleVault.Contracts;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

/// <summary>Moves one authorized original through staging or verified publication.</summary>
internal sealed class ArchiveMediaDownloader(IArchiveMetadata archive, IBinaryStore store, WorkerDiagnostics? diagnostics = null,
    DownloadService? downloadService = null)
{
    private static readonly TimeSpan AccessProbeTimeout = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<(AccountArchive Scope, long Job), DiagnosticTransfer> _operations = new();
    private readonly SharedOriginals _sharedOriginals = new(archive, store);
    private readonly ConcurrentDictionary<AccountArchive, AccessWakeScan> _accessScans = new();

    internal async Task<bool> DownloadAsync(Principal principal, LiveCaptureAuthority authority, ITelegramOriginalSource source,
        TelegramRequestBudget budget = default, Action<TelegramCaptureUnavailableException>? observeLateAccountWait = null)
    {
        AccessAdmission.InRuntime(principal, authority, () => true);
        var access = source as ITelegramChatAccessSource;
        var probeBudget = budget.Timeout > AccessProbeTimeout ? budget with { Timeout = AccessProbeTimeout } : budget;
        bool woken = false;
        bool probeTimedOut = false;
        MediaChatTarget? checkedChat = null;
        if (access is not null)
        {
            woken = await RefreshWaitingChatsAsync(principal, authority, access, probeBudget, observeLateAccountWait);
            checkedChat = AccessAdmission.InRuntime(principal, authority, () => archive.ReadMediaClaimChat(authority));
            if (checkedChat is not null)
            {
                try { await RefreshAccessAsync(access, checkedChat, probeBudget, observeLateAccountWait); }
                catch (TelegramCaptureRequestTimeoutException) { probeTimedOut = true; }
            }
        }

        long free = store.AvailableBytes;
        MediaClaimResult Claim(TelegramChatReadAccess? evidence) => AccessAdmission.InRuntime(principal, authority,
            () => archive.ClaimMediaTransfer(authority, free, checkedChat, evidence));
        var result = access is null ? Claim(null) : checkedChat is { } target
            ? access.UseKnownChatReadAccess(target.Peer, evidence =>
                Claim(probeTimedOut && evidence != TelegramChatReadAccess.Denied ? TelegramChatReadAccess.Unknown : evidence))
            : Claim(TelegramChatReadAccess.Unknown);
        if (result.Transfer is not { } transfer)
            return result.Parked || woken;
        var attempt = new MediaAgentAttempt(authority, transfer.Claim.JobId, transfer.Claim.AttemptId);
        bool report = downloadService?.Begin(attempt) == true;
        long sequence = 0;
        Report(MediaAgentStage.Active);
        var key = (authority.Scope, transfer.Claim.JobId);
        var operation = _operations.AddOrUpdate(key, _ => new(Guid.NewGuid(), 1),
            (_, prior) => prior with { Attempt = prior.Attempt + 1 });
        long started = Stopwatch.GetTimestamp();
        Record(DiagnosticLevel.Debug, DiagnosticEvent.OriginalStarted);

        using var finished = new CancellationTokenSource();
        var renewal = archive.RenewBulkClaimUntilAsync(authority, transfer.Claim.JobId, transfer.Claim.AttemptId, finished.Token);
        try
        {
            using var objectUse = store.HoldOriginalObject(transfer.Prefix.Key);
            if (!archive.IsMediaTransferCurrent(transfer))
            {
                _operations.TryRemove(new KeyValuePair<(AccountArchive Scope, long Job), DiagnosticTransfer>(key, operation));
                return true;
            }

            if (transfer.Phase == MediaRecoveryPhase.Publish)
            {
                CheckStagedStorage(() => store.MoveVerifiedStage(transfer.Prefix.Key, transfer.Prefix.Length));
                if (AccessAdmission.InRuntime(principal, authority, () => archive.TryCommitMediaVerification(transfer)))
                    Record(DiagnosticLevel.Debug, DiagnosticEvent.OriginalProgress, DiagnosticOutcome.Complete);
                return true;
            }

            if (transfer.Phase is MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished)
            {
                bool available = transfer.Phase == MediaRecoveryPhase.VerifyPublished &&
                    transfer.Checked + (transfer.VerificationChunk?.Length ?? 0) == transfer.Prefix.Length;
                bool committed;
                if (available)
                    committed = await Task.Run(() => CheckStagedStorage<bool>(
                        () => _sharedOriginals.Commit(principal, transfer, budget.Lifetime)));
                else
                {
                    CheckStagedStorage(() => store.VerifyTransferChunk(transfer.Prefix.Key, transfer.Prefix.Length,
                        transfer.VerificationChunk, published: transfer.Phase == MediaRecoveryPhase.VerifyPublished));
                    committed = AccessAdmission.InRuntime(principal, authority, () => archive.TryCommitMediaVerification(transfer));
                }
                if (committed)
                    Record(DiagnosticLevel.Debug, available ? DiagnosticEvent.OriginalPublished : DiagnosticEvent.OriginalProgress,
                        DiagnosticOutcome.Complete, transfer.VerificationChunk?.Length);
                return true;
            }

            var bytes = await budget.ReadAsync(() => source.ReadOriginalChunkAsync(transfer.Source, transfer.Prefix.Length));
            if (!archive.IsMediaTransferCurrent(transfer))
            {
                _operations.TryRemove(new KeyValuePair<(AccountArchive Scope, long Job), DiagnosticTransfer>(key, operation));
                return true;
            }
            MediaChunk? chunk = null;
            if (bytes.Bytes.Length != 0)
            {
                chunk = MediaChunk.FromBytes(transfer.Prefix.Length, bytes.Bytes);
                Report(MediaAgentStage.Received, chunk.Length);
                CheckStagedStorage(() => store.Stage(transfer.Prefix.Key, chunk, bytes.Bytes));
            }
            var preview = transfer.Prefix.Length == 0 ? OriginalPreviewTypes.FromPrefix(bytes.Bytes) : null;
            bool CommitReceived() => AccessAdmission.InRuntime(principal, authority,
                () => archive.TryCommitMediaChunk(transfer, chunk, bytes.Complete, bytes.ProtectedReference, preview, bytes.DisplayAlt));
            bool accessBlocked = false;
            bool receivedCommitted = access is null || transfer.Source.Kind == CapturedMediaKind.CustomEmoji ? CommitReceived()
                : access.UseLatestChatReadAccess(transfer.Source.Peer, evidence =>
                {
                    if (evidence != TelegramChatReadAccess.Denied)
                        return CommitReceived();
                    ParkDenied(evidence);
                    accessBlocked = true;
                    return false;
                });
            if (accessBlocked)
                Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.AccessDenied);
            if (receivedCommitted)
            {
                if (chunk is not null)
                    Report(MediaAgentStage.Committed, chunk.Length);
                Record(DiagnosticLevel.Trace, DiagnosticEvent.OriginalProgress, DiagnosticOutcome.Complete, chunk?.Length);
            }
        }
        catch (TelegramOriginalSizeLimitException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.SourceSizeLimit);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.Unavailable);
        }
        catch (TelegramOriginalUnavailableException)
        {
            bool terminal = access is null ? FinishUnavailable(TelegramChatReadAccess.Readable)
                : access.UseLatestChatReadAccess(transfer.Source.Peer, FinishUnavailable);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed,
                terminal ? DiagnosticOutcome.Unavailable : DiagnosticOutcome.AccessDenied);
        }
        catch (TelegramOriginalChatAccessDeniedException)
        {
            // An earlier request can return after newer, authoritative readable evidence. Recheck at the next claim.
            if (access is not null)
                access.UseLatestChatReadAccess(transfer.Source.Peer, evidence =>
                {
                    ParkDenied(evidence);
                    return true;
                });
            else
                ParkDenied(TelegramChatReadAccess.Denied);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.AccessDenied);
        }
        catch (TelegramOriginalChatAccessUnconfirmedException)
        {
            if (access is null)
                ParkDenied(TelegramChatReadAccess.Unknown);
            else
                access.UseLatestChatReadAccess(transfer.Source.Peer, evidence =>
                {
                    ParkDenied(evidence);
                    return true;
                });
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.AccessDenied);
        }
        catch (TelegramOriginalAmbiguousException)
        {
            RecordItemFailure(DateTimeOffset.UtcNow, DiagnosticOutcome.Unavailable);
        }
        catch (TelegramOriginalReferenceInvalidException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.IntegrityRepair);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.InvalidData);
        }
        catch (TelegramCaptureUnavailableException delay) when (delay is
            { FloodWait: false, Phase: DiagnosticPhase.FileRequest, RpcReason: TelegramRpcReason.RpcTimeout })
        {
            RecordItemFailure(delay.RetryAt, DiagnosticOutcome.Transport, delay);
        }
        catch (TelegramCaptureUnavailableException delay) when (!delay.FloodWait &&
            delay.Kind == TelegramCaptureFailureKind.SourceRequest && delay.RpcCode is >= 400 and < 500 &&
            delay.Phase is DiagnosticPhase.FileRequest or DiagnosticPhase.FileReferenceRefresh)
        {
            RecordItemFailure(delay.RetryAt, DiagnosticOutcome.Unavailable, delay);
        }
        catch (TelegramCaptureUnavailableException delay) when (!delay.FloodWait)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Offline, delay.RetryAt);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.Transport, delay: delay);
            if (delay.Kind is TelegramCaptureFailureKind.ClientConnection or TelegramCaptureFailureKind.LocalSession)
                throw;
        }
        catch (TelegramCaptureUnavailableException delay)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Telegram, delay.RetryAt);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.Backoff, delay: delay);
            throw;
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Authorization);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.AccessDenied);
            throw;
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            // Keep the item delay before the account retires its stuck client and requeues running work.
            RecordItemFailure(DateTimeOffset.UtcNow, DiagnosticOutcome.Transport);
            throw;
        }
        catch (OperationCanceledException) when (budget.Lifetime.IsCancellationRequested)
        {
            _operations.TryRemove(new KeyValuePair<(AccountArchive Scope, long Job), DiagnosticTransfer>(key, operation));
            throw;
        }
        catch (IOException error) when ((uint)error.HResult is 0x80070070 or 0x80070027)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.StoragePressure);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.StoragePressure);
        }
        catch (DamagedStagedOriginalException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.StagedOriginalDamaged);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.InvalidData);
        }
        catch (Exception error) when (error is DirectoryNotFoundException or DriveNotFoundException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.StorageMissing);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.Unavailable);
        }
        catch (FileNotFoundException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.IntegrityRepair);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.Unavailable);
        }
        catch (InvalidDataException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.IntegrityRepair);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalFailed, DiagnosticOutcome.InvalidData);
        }
        catch (IOException)
        {
            archive.DeferMediaTransfer(transfer, null);
            Record(DiagnosticLevel.Warn, DiagnosticEvent.OriginalRetry, DiagnosticOutcome.Io);
        }
        finally
        {
            Report(MediaAgentStage.Finished);
            await finished.CancelAsync();
            await renewal;
        }
        return true;

        void ParkDenied(TelegramChatReadAccess evidence)
        {
            if (evidence == TelegramChatReadAccess.Denied)
                archive.DeferMediaTransfer(transfer, ArchiveJobCondition.WaitingForChatAccess);
            else if (evidence == TelegramChatReadAccess.Unknown)
                archive.DeferMediaTransfer(transfer, ArchiveJobCondition.ChatAccessUnconfirmed, DateTimeOffset.UtcNow.AddSeconds(5));
            else
                archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Offline, DateTimeOffset.UtcNow);
        }

        bool FinishUnavailable(TelegramChatReadAccess evidence)
        {
            if (evidence != TelegramChatReadAccess.Readable)
            {
                ParkDenied(evidence);
                return false;
            }
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.SourceRevisionUnavailable);
            return true;
        }

        void RecordItemFailure(DateTimeOffset retryAt, DiagnosticOutcome outcome, TelegramCaptureUnavailableException? delay = null)
        {
            (bool Blocked, DateTimeOffset? Scheduled) Decide(TelegramChatReadAccess evidence)
            {
                if (evidence == TelegramChatReadAccess.Denied && transfer.Source.Kind != CapturedMediaKind.CustomEmoji)
                {
                    ParkDenied(evidence);
                    return (true, null);
                }
                return (false, archive.DeferTimedOutMediaTransfer(transfer, retryAt));
            }
            var result = access is null ? Decide(TelegramChatReadAccess.Unknown)
                : access.UseLatestChatReadAccess(transfer.Source.Peer, Decide);
            Record(DiagnosticLevel.Warn, result.Scheduled is null ? DiagnosticEvent.OriginalFailed : DiagnosticEvent.OriginalRetry,
                result.Blocked ? DiagnosticOutcome.AccessDenied : outcome, delay: delay, scheduledAt: result.Scheduled);
        }

        void Report(MediaAgentStage stage, int bytes = 0)
        {
            if (report)
                downloadService!.Report(new(attempt, ++sequence, stage, bytes));
        }

        void Record(DiagnosticLevel level, DiagnosticEvent step, DiagnosticOutcome? outcome = null, long? count = null,
            TelegramCaptureUnavailableException? delay = null, DateTimeOffset? scheduledAt = null)
        {
            if (step is DiagnosticEvent.OriginalPublished or DiagnosticEvent.OriginalFailed or DiagnosticEvent.OriginalRetry)
                _operations.TryRemove(new KeyValuePair<(AccountArchive Scope, long Job), DiagnosticTransfer>(key, operation));
            var deadline = scheduledAt ?? delay?.RetryAt;
            int? retryAfter = step != DiagnosticEvent.OriginalRetry || deadline is null ? null
                : (int)Math.Clamp(Math.Ceiling((deadline.Value - DateTimeOffset.UtcNow).TotalSeconds), 0, int.MaxValue);
            diagnostics?.Write(new(level, DiagnosticComponent.Media, step, operation.Id, Outcome: outcome, Count: count,
                Attempt: operation.Attempt, ElapsedMs: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                RpcCode: delay?.RpcCode, RetryAfterSeconds: retryAfter, RpcReason: delay?.RpcReason, Phase: delay?.Phase));
        }
    }

    private void CheckStagedStorage(Action check) => CheckStagedStorage(() =>
    {
        check();
        return true;
    });

    private T CheckStagedStorage<T>(Func<T> check)
    {
        try { return check(); }
        catch (Exception error) when (error is FileNotFoundException or EndOfStreamException or InvalidDataException)
        {
            if (!OriginalOperations.VolumeAvailable(store))
                throw new DirectoryNotFoundException("The original volume is unavailable.", error);
            throw new DamagedStagedOriginalException(error);
        }
    }

    private sealed class DamagedStagedOriginalException(Exception cause) : IOException("The staged original failed verification.", cause);

    private async Task<bool> RefreshWaitingChatsAsync(Principal principal, LiveCaptureAuthority authority,
        ITelegramChatAccessSource access, TelegramRequestBudget budget, Action<TelegramCaptureUnavailableException>? observeLateAccountWait)
    {
        var scan = _accessScans.GetOrAdd(authority.Scope, _ => new());
        if (!scan.Turn.Wait(0))
            return false;
        try
        {
            if (scan.NextScan > DateTimeOffset.UtcNow)
                return false;
            scan.NextScan = DateTimeOffset.UtcNow.AddSeconds(2);

            bool woken = false;
            var page = AccessAdmission.InRuntime(principal, authority, () => archive.ReadWaitingMediaChats(authority, scan.After));
            foreach (var target in page)
            {
                scan.After = target.Chat;
                try
                {
                    if (await RefreshAccessAsync(access, target, budget, observeLateAccountWait) == TelegramChatReadAccess.Readable)
                        woken |= access.UseKnownChatReadAccess(target.Peer, evidence =>
                            AccessAdmission.InRuntime(principal, authority, () => archive.WakeMediaChat(authority, target, evidence)));
                }
                catch (TelegramCaptureRequestTimeoutException)
                {
                    // One peer's unanswered access check must leave the rest of the page eligible.
                }
            }
            if (page.Count < 8)
                scan.After = 0;
            return woken;
        }
        finally { scan.Turn.Release(); }
    }

    private static async Task<TelegramChatReadAccess> RefreshAccessAsync(ITelegramChatAccessSource access,
        MediaChatTarget target, TelegramRequestBudget budget, Action<TelegramCaptureUnavailableException>? observeLateAccountWait)
    {
        Task<TelegramChatReadAccess>? pending = null;
        try
        {
            return await budget.ReadAsync(() => pending = access.RefreshChatReadAccessAsync(target.Peer, target.ProtectedPeers));
        }
        catch (TelegramCaptureRequestTimeoutException)
        {
            if (pending is not null && observeLateAccountWait is not null)
                TelegramRequestBudget.Observe(ObserveLateWaitAsync(pending, observeLateAccountWait));
            throw;
        }
    }

    private static async Task ObserveLateWaitAsync(Task<TelegramChatReadAccess> pending,
        Action<TelegramCaptureUnavailableException> observeLateAccountWait)
    {
        try { await pending; }
        catch (TelegramCaptureUnavailableException delay) when (delay is { FloodWait: true, RetryScope: TelegramRetryScope.Account })
        {
            observeLateAccountWait(delay);
        }
    }

    private sealed class AccessWakeScan
    {
        internal SemaphoreSlim Turn { get; } = new(1);
        internal DateTimeOffset NextScan { get; set; }
        internal long After { get; set; }
    }

    private sealed record DiagnosticTransfer(Guid Id, int Attempt);
}
