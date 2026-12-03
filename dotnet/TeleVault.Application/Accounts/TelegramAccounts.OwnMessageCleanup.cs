using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramAccounts
{
    private const int CleanupBatchSize = 20;

    internal OwnMessageCleanup BeginCleanup(Principal principal, AccountArchive scope, OwnMessagePreviewTarget target, OwnMessageWindow window) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            lock (_state)
            {
                _ = Runtime(scope);
                return archive.BeginOwnMessageCleanup(scope, target.Chat, principal.ApplicationUser, window, DateTimeOffset.UtcNow);
            }
        }, WorkspaceRole.Owner);

    internal Guid CompleteDiscovery(AccountArchive scope, OwnMessageCleanup run, IReadOnlyList<OwnMessageCandidate> messages,
        bool acknowledgeMissing)
    {
        var ready = run with
        {
            Phase = OwnMessageCleanupPhase.AwaitingConfirmation,
            Pending = messages.Select(message => message.Id).Distinct().ToArray(),
            Total = messages.Count,
            AcknowledgeMissing = acknowledgeMissing,
            Expires = DateTimeOffset.UtcNow.AddMinutes(10),
        };
        if (ready.Total != ready.Pending.Count || ready.Pending.Any(id => id <= 0))
            throw new InvalidDataException("Invalid cleanup candidates.");
        return SaveCleanup(scope, run, ready).Id;
    }

    internal void ReleaseDiscovery(AccountArchive scope, OwnMessageCleanup run, OwnMessageCleanupPhase phase) =>
        archive.TrySaveOwnMessageCleanup(scope, run, run with { Phase = phase });

    internal void AbandonCleanup(AccountArchive scope, long chat, Guid id)
    {
        lock (_state)
        {
            if (archive.ReadOwnMessageCleanup(scope, chat, id) is { Phase: OwnMessageCleanupPhase.AwaitingConfirmation } run)
                archive.TrySaveOwnMessageCleanup(scope, run, run with { Phase = OwnMessageCleanupPhase.Canceled });
        }
    }

    internal OwnMessageCleanupStatus? CleanupStatus(Principal principal, AccountArchive scope, long chat, Guid? id) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            var run = archive.ReadOwnMessageCleanup(scope, chat, id);
            if (id.HasValue && (run is null || run.Actor != principal.ApplicationUser))
                throw new KeyNotFoundException();
            return run?.Actor == principal.ApplicationUser ? run.Status() : null;
        }, WorkspaceRole.Owner);

    internal OwnMessageCleanupStatus ConfirmCleanup(Principal principal, AccountArchive scope, long chat, Guid id, ConfirmOwnMessageCleanup confirmation) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            lock (_state)
            {
                var run = RequireCleanup(scope, chat, id, principal.ApplicationUser);
                if (run.Phase != OwnMessageCleanupPhase.AwaitingConfirmation)
                    return run.Status();
                if (run.Expires <= DateTimeOffset.UtcNow || !CleanupSessionMatches(scope, run))
                    throw new TelegramAccountConflictException();
                if (run.AcknowledgeMissing && !confirmation.AcknowledgeMissingBackups)
                    throw new ArgumentException("Acknowledge the messages with missing or incomplete backups.");
                var runtime = Runtime(scope);
                var account = Read(scope);
                var target = archive.ReadOwnMessagePreviewTarget(scope, chat);
                if (runtime.Recovery is not null || runtime.TelegramRetryAt > CaptureNow ||
                    MountClient(runtime, account) is not IOwnMessageCleanupSource source)
                    throw new TelegramAccountConflictException();
                var previous = runtime.Pending;
                var bulk = runtime.Bulk;
                var confirmed = SaveCleanup(scope, run, run with { Phase = OwnMessageCleanupPhase.Removing });
                var stopped = _captureStop.Token;
                Schedule(runtime, async () =>
                {
                    await RunCleanupAsync(principal, scope, target.Peer, confirmed, source, previous, bulk, stopped);
                    return true;
                });
                return confirmed.Status();
            }
        }, WorkspaceRole.Owner);

    internal OwnMessageCleanupStatus CancelCleanup(Principal principal, AccountArchive scope, long chat, Guid id) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            lock (_state)
            {
                var run = RequireCleanup(scope, chat, id, principal.ApplicationUser);
                return (run.Phase switch
                {
                    OwnMessageCleanupPhase.Removing => SaveCleanup(scope, run, run with { CancelRequested = true }),
                    OwnMessageCleanupPhase.Discovering or OwnMessageCleanupPhase.AwaitingConfirmation =>
                        SaveCleanup(scope, run, run with { Phase = OwnMessageCleanupPhase.Canceled }),
                    _ => run,
                }).Status();
            }
        }, WorkspaceRole.Owner);

    private async Task RunCleanupAsync(Principal principal, AccountArchive scope, TelegramPeer peer, OwnMessageCleanup original,
        IOwnMessageCleanupSource source, Task? previous, Task? bulk, CancellationToken cancellation)
    {
        OwnMessageCleanupIssue end = OwnMessageCleanupIssue.Interrupted;
        try
        {
            await DrainCommandAsync(previous);
            await DrainCommandAsync(bulk);
            var protectedPeers = archive.ReadLiveResume(scope).ProtectedPeers;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var run = CurrentCleanup(principal, scope, original);
                if (run.CancelRequested || run.Pending.Count == 0)
                {
                    SaveCleanup(scope, run, run with { Phase = run.CancelRequested
                        ? OwnMessageCleanupPhase.Canceled : OwnMessageCleanupPhase.Completed });
                    return;
                }

                var ids = run.Pending.Take(CleanupBatchSize).ToArray();
                var checkedBatch = await source.InspectOwnMessagesAsync(peer, run.User, run.Window, ids, protectedPeers, cancellation);
                if (!checkedBatch.AccessConfirmed)
                {
                    end = OwnMessageCleanupIssue.AccessChanged;
                    return;
                }
                if (ids.Any(id => Presence(checkedBatch, id) == OwnMessagePresence.Unknown))
                {
                    end = OwnMessageCleanupIssue.Unverified;
                    return;
                }

                var eligible = ids.Where(id => Presence(checkedBatch, id) == OwnMessagePresence.Eligible).ToArray();
                run = CurrentCleanup(principal, scope, original);
                if (run.CancelRequested)
                    continue;
                cancellation.ThrowIfCancellationRequested();
                run = SaveCleanup(scope, run, run with
                {
                    Submitted = eligible,
                    Pending = run.Pending.Skip(ids.Length).ToArray(),
                    AlreadyAbsent = run.AlreadyAbsent + ids.Count(id => Presence(checkedBatch, id) == OwnMessagePresence.Absent),
                    Skipped = run.Skipped + ids.Count(id => Presence(checkedBatch, id) == OwnMessagePresence.OtherMessage),
                });
                if (eligible.Length == 0)
                    continue;

                var sent = await source.RemoveOwnMessagesAsync(peer, eligible, protectedPeers, cancellation);
                if (sent.Issue == OwnMessageCleanupIssue.RateLimited)
                {
                    lock (_state)
                        StopCleanup(scope, original, OwnMessageCleanupIssue.RateLimited, sent.RetryAfter);
                    return;
                }
                var verified = await source.InspectOwnMessagesAsync(peer, run.User, run.Window, eligible, protectedPeers, cancellation);
                lock (_state)
                {
                    run = RequireCleanup(scope, original.Chat, original.Id, original.Actor);
                    var outcome = ReconcileCleanup(run, verified);
                    bool stop = outcome.Submitted.Count != 0 ||
                        outcome.Pending.Count != run.Pending.Count || !verified.AccessConfirmed;
                    if (stop)
                    {
                        SaveCleanup(scope, run, outcome with
                        {
                            Phase = run.CancelRequested ? OwnMessageCleanupPhase.Canceled : OwnMessageCleanupPhase.Stopped,
                            Issue = sent.Issue ?? (verified.AccessConfirmed ? OwnMessageCleanupIssue.Unverified : OwnMessageCleanupIssue.AccessChanged),
                            RetryAfter = sent.RetryAfter,
                        });
                        return;
                    }
                    SaveCleanup(scope, run, outcome);
                }
            }
        }
        catch (Exception error) when (error is BrowserAccessExpiredException or KeyNotFoundException)
        {
            end = OwnMessageCleanupIssue.AccessChanged;
        }
        catch (TelegramCaptureUnavailableException unavailable)
        {
            lock (_state)
                StopCleanup(scope, original, unavailable.FloodWait ? OwnMessageCleanupIssue.RateLimited : OwnMessageCleanupIssue.Unverified,
                    unavailable.FloodWait ? unavailable.RetryAt : null);
        }
        catch (Exception error) when (error is OperationCanceledException or TelegramSourceAuthorizationLostException or
            TelegramAccountConflictException or IOException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
        }
        finally
        {
            lock (_state)
                StopCleanup(scope, original, end);
        }
    }

    private static OwnMessagePresence Presence(OwnMessageBatchRead response, int id) =>
        response.Messages.GetValueOrDefault(id, OwnMessagePresence.Unknown);

    private static OwnMessageCleanup ReconcileCleanup(OwnMessageCleanup run, OwnMessageBatchRead reply)
    {
        if (!reply.AccessConfirmed)
            return run;
        return run with
        {
            Removed = run.Removed + run.Submitted.Count(id => Presence(reply, id) == OwnMessagePresence.Absent),
            Pending = [.. run.Submitted.Where(id => Presence(reply, id) == OwnMessagePresence.Eligible), .. run.Pending],
            Submitted = run.Submitted.Where(id => Presence(reply, id) is OwnMessagePresence.Unknown or OwnMessagePresence.OtherMessage).ToArray(),
        };
    }

    private OwnMessageCleanup CurrentCleanup(Principal principal, AccountArchive scope, OwnMessageCleanup original) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            var run = RequireCleanup(scope, original.Chat, original.Id, original.Actor);
            if (!CleanupSessionMatches(scope, run) || run.Phase != OwnMessageCleanupPhase.Removing)
                throw new KeyNotFoundException();
            return run;
        }, WorkspaceRole.Owner);

    private bool CleanupSessionMatches(AccountArchive scope, OwnMessageCleanup run) =>
        archive.ReadTelegramAccount(scope)?.Authorization is { Phase: TelegramAccountPhase.Connected } authorization &&
        authorization.Generation == run.Generation && authorization.TelegramUser == run.User;

    private OwnMessageCleanup RequireCleanup(AccountArchive scope, long chat, Guid id, long actor) =>
        archive.ReadOwnMessageCleanup(scope, chat, id) is { } run && run.Actor == actor ? run : throw new KeyNotFoundException();

    private OwnMessageCleanup SaveCleanup(AccountArchive scope, OwnMessageCleanup before, OwnMessageCleanup after) =>
        archive.TrySaveOwnMessageCleanup(scope, before, after) ?? throw new TelegramAccountConflictException();

    private void StopCleanup(AccountArchive scope, OwnMessageCleanup original, OwnMessageCleanupIssue issue, DateTimeOffset? retry = null)
    {
        if (archive.ReadOwnMessageCleanup(scope, original.Chat, original.Id) is { HoldsCapture: true } run)
            archive.TrySaveOwnMessageCleanup(scope, run, run with
            {
                Phase = run.CancelRequested ? OwnMessageCleanupPhase.Canceled : OwnMessageCleanupPhase.Stopped, Issue = issue, RetryAfter = retry,
            });
    }

    private void RecoverCleanup(AccountArchive scope)
    {
        if (archive.ReadActiveOwnMessageCleanup(scope) is { } run)
            StopCleanup(scope, run, OwnMessageCleanupIssue.Interrupted);
        if (archive.ReadOwnMessageCleanup(scope) is { Submitted.Count: > 0 } interrupted)
            Runtime(scope).CleanupRecovery = interrupted;
    }

    private void MaintainCleanup(AccountArchive scope, AccountRuntime runtime)
    {
        if (archive.ReadActiveOwnMessageCleanup(scope) is { Phase: not OwnMessageCleanupPhase.Removing } run &&
            (run.Expires <= DateTimeOffset.UtcNow || !CleanupSessionMatches(scope, run)))
            StopCleanup(scope, run, OwnMessageCleanupIssue.Interrupted);
        if (runtime.CleanupRecovery is not { } interrupted || interrupted.RetryAfter > DateTimeOffset.UtcNow ||
            runtime.Pending is { IsCompleted: false } || runtime.Recovery is not null || runtime.TelegramRetryAt > CaptureNow ||
            runtime.Client is not IOwnMessageCleanupSource source)
            return;
        runtime.CleanupRecovery = null;
        if (CleanupSessionMatches(scope, interrupted) &&
            archive.ReadWorkspaceAccess(scope.WorkspaceId, interrupted.Actor) is { Role: WorkspaceRole.Owner } access &&
            access.Accounts.Contains(scope.AccountId))
        {
            var stopping = _captureStop.Token;
            Schedule(runtime, () => RecoverSubmittedAsync(scope, source, interrupted, stopping));
        }
    }

    private async Task<bool> RecoverSubmittedAsync(AccountArchive scope, IOwnMessageCleanupSource source,
        OwnMessageCleanup run, CancellationToken cancellation)
    {
        try
        {
            var target = archive.ReadOwnMessagePreviewTarget(scope, run.Chat);
            var reply = await source.InspectOwnMessagesAsync(target.Peer, run.User, run.Window, run.Submitted,
                archive.ReadLiveResume(scope).ProtectedPeers, cancellation);
            if (CleanupSessionMatches(scope, run) && reply.AccessConfirmed)
            {
                var outcome = ReconcileCleanup(run, reply);
                if (outcome is { Phase: OwnMessageCleanupPhase.Stopped, Pending.Count: 0, Submitted.Count: 0 })
                    outcome = outcome with { Phase = OwnMessageCleanupPhase.Completed, Issue = null, RetryAfter = null };
                archive.TrySaveOwnMessageCleanup(scope, run, outcome);
            }
            return true;
        }
        catch (Exception error) when (error is KeyNotFoundException or TelegramCaptureUnavailableException or
            TelegramSourceAuthorizationLostException or OperationCanceledException or IOException or InvalidDataException)
        {
            return false;
        }
    }
}
