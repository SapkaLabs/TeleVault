using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int FinishedWorkCleanupBatch = 1024;

    public void MaintainArchiveRetention(int coveragePerAccount, int coverageOverall)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(coveragePerAccount);
        ArgumentOutOfRangeException.ThrowIfLessThan(coverageOverall, coveragePerAccount);

        Write(db =>
        {
            PruneCoverage(db, coveragePerAccount, coverageOverall);
            PruneFinishedWork(db);
        });
    }

    private static void PruneCoverage(ArchiveDbContext db, int perAccount, int overall)
    {
        var coverage = db.Set<CoverageInterval>();
        var accounts = coverage.GroupBy(row => new { row.WorkspaceId, row.AccountId })
            .Where(rows => rows.Count() > perAccount).Select(rows => rows.Key).ToArray();
        foreach (var account in accounts)
        {
            var history = coverage.Where(row => row.WorkspaceId == account.WorkspaceId && row.AccountId == account.AccountId);
            var oldestRetained = history.OrderByDescending(row => row.Id).Skip(perAccount - 1)
                .Select(row => row.Id).First();
            history.Where(row => row.Id < oldestRetained).ExecuteDelete();
        }

        var floor = coverage.OrderByDescending(row => row.Id).Skip(overall - 1)
            .Select(row => (CoverageId?)row.Id).FirstOrDefault();
        if (floor is { } oldest)
            coverage.Where(row => row.Id < oldest).ExecuteDelete();
    }

    private static void PruneFinishedWork(ArchiveDbContext db)
    {
        var jobs = db.Set<ArchiveJob>();
        var originals = db.Set<MediaAcquisition>();
        var attempts = db.Set<JobAttempt>();
        var finished = jobs.Where(job => (job.Status == ArchiveJobStatus.Complete ||
            job.Status == ArchiveJobStatus.SourceUnavailable && job.Kind == ArchiveJobKind.Media &&
                job.Condition == ArchiveJobCondition.SourceRevisionUnavailable) && job.AttemptId == null &&
            !attempts.Any(attempt => attempt.WorkspaceId == job.WorkspaceId && attempt.AccountId == job.AccountId &&
                attempt.JobId == job.Id && attempt.Result == null) &&
            (job.Kind == ArchiveJobKind.Reconciliation ||
             job.Kind == ArchiveJobKind.Backfill && job.Peer.InitialBackfillComplete ||
             job.Kind == ArchiveJobKind.Media && originals.Any(original => original.WorkspaceId == job.WorkspaceId &&
                 original.AccountId == job.AccountId && original.JobId == job.Id && original.MediaId == job.MediaId &&
                 (original.Phase == MediaRecoveryPhase.Available && !original.Damaged ||
                  original.Outcome == ArchiveJobCondition.SourceRevisionUnavailable))));

        // Stable job IDs let each statement use the same bounded set after dependent rows are deleted.
        var candidates = finished.OrderBy(job => job.Id).ThenBy(job => job.WorkspaceId).Take(FinishedWorkCleanupBatch)
            .Select(job => new { job.WorkspaceId, job.AccountId, job.Id }).ToArray();
        foreach (var account in candidates.GroupBy(job => (job.WorkspaceId, job.AccountId)))
        {
            var scope = new AccountArchive(account.Key.WorkspaceId.Value, account.Key.AccountId.Value);
            var ids = account.Select(job => job.Id).ToArray();
            db.InAccount<BackfillCursor>(scope).Where(cursor => ids.Contains(cursor.JobId)).ExecuteDelete();
            db.InAccount<JobAttempt>(scope).Where(attempt => ids.Contains(attempt.JobId)).ExecuteDelete();
            db.InAccount<ArchiveJob>(scope).Where(job => ids.Contains(job.Id)).ExecuteDelete();
        }

        attempts.Where(attempt => attempt.Result != null &&
            (attempt.Result == AttemptOutcome.Progress ||
             attempts.Any(newer => newer.WorkspaceId == attempt.WorkspaceId && newer.AccountId == attempt.AccountId &&
                 newer.JobId == attempt.JobId && newer.Id > attempt.Id && newer.Result != null)))
            .ExecuteDelete();
    }
}
