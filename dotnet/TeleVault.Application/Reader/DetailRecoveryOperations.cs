using System.Data.Common;
using System.Security.Cryptography;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class DetailRecoveryOperations(IArchiveMetadata archive, TimeProvider? clock = null)
{
    internal DetailRecoveryStatus Status(Principal principal, AccountArchive scope, long chat)
    {
        var report = AccessAdmission.InAccount(principal, scope, () => archive.ReadDetailRecovery(scope, chat));
        bool canRun;
        try { canRun = AccessAdmission.InAccount(principal, scope, () => true, WorkspaceRole.Operator); }
        catch (KeyNotFoundException) { canRun = false; }
        return new(canRun, report);
    }

    internal DetailRecoveryReport Queue(Principal principal, AccountArchive scope, long chat, DetailRecoverySelection selection) =>
        AccessAdmission.InAccount(principal, scope, () => archive.QueueDetailRecovery(scope, chat, selection), WorkspaceRole.Operator);

    internal async Task<bool> ReceiveAsync(Principal principal, LiveCaptureAuthority authority, ITelegramDetailSource source,
        TelegramRequestBudget budget = default)
    {
        if (AccessAdmission.InRuntime(principal, authority, () => archive.TryClaimDetailRecovery(authority)) is not { } work)
            return false;
        using var finished = new CancellationTokenSource();
        var renewal = archive.RenewBulkClaimUntilAsync(authority, work.Job, work.Attempt, finished.Token);
        try
        {
            var resume = archive.ReadLiveResume(authority.Scope);
            var observations = await budget.ReadAsync(() => source.ReadDetailsAsync(work.Request, resume.ProtectedPeers));
            AccessAdmission.InRuntime(principal, authority, () => archive.TryCommitDetailRecovery(work, observations));
        }
        catch (TelegramCaptureUnavailableException delay)
        {
            archive.RetryDetailRecovery(work, delay.RetryAt, delay.FloodWait ? ArchiveJobCondition.Telegram : ArchiveJobCondition.Offline);
            if (delay.FloodWait)
                throw;
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            archive.RetryDetailRecovery(work, Now, ArchiveJobCondition.Authorization);
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or DbException or CryptographicException)
        {
            archive.RetryDetailRecovery(work, Now);
        }
        finally
        {
            await finished.CancelAsync();
            await renewal;
        }
        return true;
    }

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();
}
