using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class OwnMessagePreviewOperations(IArchiveMetadata archive, IBinaryStore store, TelegramAccounts accounts, TimeProvider clock)
{
    internal void AbandonCleanup(AccountArchive scope, long chat, Guid id) => accounts.AbandonCleanup(scope, chat, id);

    internal async Task<OwnMessagePreviewResponse> PreviewAsync(Principal grant, AccountArchive scope, long chat,
        OwnMessagePreviewSelection selection, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report = null,
        bool cleanup = false)
    {
        var target = AccessAdmission.InAccount(grant, scope, () => archive.ReadOwnMessagePreviewTarget(scope, chat), WorkspaceRole.Owner);
        var window = OwnMessageWindow.Resolve(selection, clock);
        var run = cleanup ? accounts.BeginCleanup(grant, scope, target, window) : null;
        bool awaitingConfirmation = false;
        try
        {
            var preview = await ReadPreviewAsync(grant, scope, target, window, run, cancellation, report);
            awaitingConfirmation = preview is OwnMessagePreviewResponse.Read { Cleanup: not null };
            return preview;
        }
        finally
        {
            if (run is not null && !awaitingConfirmation)
                accounts.ReleaseDiscovery(scope, run, cancellation.IsCancellationRequested
                    ? OwnMessageCleanupPhase.Canceled : OwnMessageCleanupPhase.Stopped);
        }
    }

    private async Task<OwnMessagePreviewResponse> ReadPreviewAsync(Principal grant, AccountArchive scope,
        OwnMessagePreviewTarget target, OwnMessageWindow window, OwnMessageCleanup? run, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        budget.CancelAfter(TimeSpan.FromMinutes(8));
        var pending = accounts.PreviewOwnMessagesAsync(grant, scope, target, window, budget.Token, report);
        OwnMessageSourcePreview source;
        try { source = await pending.WaitAsync(budget.Token); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            source = new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TryAgainLater);
        }
        return AccessAdmission.InAccount(grant, scope, () =>
        {
            if (source is OwnMessageSourcePreview.Unavailable unavailable)
                return new OwnMessagePreviewResponse.Unavailable(unavailable.Problem, unavailable.RetryAt);

            var read = (OwnMessageSourcePreview.Read)source;
            var account = archive.ReadTelegramAccount(scope) ?? throw new KeyNotFoundException();
            Guid? cleanup = null;
            OwnMessageBackupCounts? backups = null;
            if (run is not null && read.Candidates.Count > 0 && read.Problem is null)
            {
                backups = CountBackups(scope, target.Chat, read.Candidates, cancellation);
                cleanup = accounts.CompleteDiscovery(scope, run, read.Candidates, backups.Missing + backups.Incomplete > 0);
            }
            return (OwnMessagePreviewResponse)new OwnMessagePreviewResponse.Read(new(scope.AccountId, account.Name),
                new(target.Chat, target.Name), window, read.Coverage, read.Problem, read.Candidates.Count, backups, cleanup, read.RetryAt);
        }, WorkspaceRole.Owner);
    }

    private OwnMessageBackupCounts CountBackups(AccountArchive scope, long chat,
        IReadOnlyList<OwnMessageCandidate> candidates, CancellationToken cancellation)
    {
        var backups = archive.ReadOwnMessageBackups(scope, chat, candidates);
        int missing = 0;
        int incomplete = 0;
        foreach (var candidate in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            var status = BackupStatus(candidate, backups.GetValueOrDefault(candidate.Id) ?? []);
            if (status == OwnMessageBackupStatus.Missing)
                missing++;
            if (status == OwnMessageBackupStatus.Incomplete)
                incomplete++;
        }
        return new(missing, incomplete);
    }

    private OwnMessageBackupStatus BackupStatus(OwnMessageCandidate candidate, IReadOnlyList<OwnMessageBackup> backups) =>
        backups.Count == 0 ? OwnMessageBackupStatus.Missing : backups.Any(backup =>
            candidate.Fingerprint.AsSpan().SequenceEqual(backup.Fingerprint) &&
            candidate.OriginalPositions.All(position => backup.Originals.Any(original =>
                original.Position == position && IsPresent(original))))
            ? OwnMessageBackupStatus.BackedUp : OwnMessageBackupStatus.Incomplete;

    private bool IsPresent(OwnMessageOriginal original)
    {
        try
        {
            using var file = store.OpenPublishedOriginal(original.Key, original.Length);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }
}
