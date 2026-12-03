using System.Data.Common;
using Microsoft.Extensions.Hosting;

namespace TeleVault.Worker.Storage;

internal sealed class RetiredOriginalMaintenance(SharedOriginals originals) : BackgroundService
{
    private const int BatchSize = 128;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        long after = 0;
        do
        {
            try
            {
                var reclaimed = originals.Reclaim(null, after, BatchSize, stoppingToken);
                after = reclaimed.Considered == BatchSize ? reclaimed.After : 0;
            }
            catch (DbException) { /* The remaining retirement records will be retried after the next tick. */ }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
