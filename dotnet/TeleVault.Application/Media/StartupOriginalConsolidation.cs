using System.Data.Common;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class StartupOriginalConsolidation(IArchiveMetadata archive, OriginalConsolidation consolidation) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            if (ProcessPending(stoppingToken))
                return;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal bool ProcessPending(CancellationToken cancellation)
    {
        try
        {
            foreach (var upgrade in archive.ReadOriginalConsolidationUpgrades(cancellation))
            {
                try { consolidation.RunUpgrade(upgrade, cancellation); }
                catch (Exception error) when (error is DbException or ArchiveQueryBusyException or
                    OriginalConsolidationBusyException or TelegramAccountConflictException)
                {
                    // A durable cursor lets the next tick retry this account independently.
                }
            }
            return archive.ReadOriginalConsolidationUpgrades(cancellation).Count == 0;
        }
        catch (Exception error) when (error is DbException or ArchiveQueryBusyException)
        {
            return false;
        }
    }
}
