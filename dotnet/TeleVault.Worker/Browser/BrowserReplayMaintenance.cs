using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserReplayMaintenance(SqliteArchiveMetadata archive) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { archive.MaintainBrowserReplay(workspace: 1); }
            catch (SqliteException) { /* Retention is enforced at every append and replay, as well as on the next tick. */ }
        }
    }
}
