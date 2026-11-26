using System.Data.Common;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker;

internal sealed class ArchiveRetentionMaintenance(
    IArchiveMetadata archive, int coveragePerAccount = 100, int coverageOverall = 1000, TimeSpan? interval = null)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval ?? TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { archive.MaintainArchiveRetention(coveragePerAccount, coverageOverall); }
            catch (DbException) { /* All retention writes roll back together. Retry on the next tick. */ }
        }
    }
}
