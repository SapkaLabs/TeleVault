using System.Collections.Immutable;
using System.Data.Common;
using Microsoft.Extensions.Hosting;

namespace TeleVault.Worker.Storage;

/// <summary>Publishes the current download view for authorized dashboard consumers.</summary>
internal sealed class DownloadService(IArchiveMetadata archive, TimeProvider clock, RecentMediaDownloads downloads)
    : BackgroundService
{
    private const int WorkspaceLimit = 32;
    private const int AccountLimit = 256;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReportLifetime = TimeSpan.FromSeconds(30);
    private Snapshot? _snapshot;
    private readonly MediaAgentReports _reports = new(clock);

    internal bool Begin(MediaAgentAttempt attempt) => _reports.Begin(attempt);

    internal bool Report(MediaAgentReport report)
    {
        if (!_reports.TryReport(report))
            return false;
        if (report.Stage == MediaAgentStage.Committed && report.Bytes != 0)
            downloads.Record(report.Attempt.Authority, report.Bytes);
        return true;
    }

    internal DashboardMediaWork? Read(LiveCaptureAuthority authority, DashboardCaptureState capture)
    {
        var current = Volatile.Read(ref _snapshot);
        if (current is null || !current.Work.TryGetValue(authority.Scope.WorkspaceId, out var workspace))
            return null;
        if (!workspace.TryGetValue(authority.Scope.AccountId, out var work))
            return null;
        var now = clock.GetUtcNow();
        var samples = downloads.Read(authority);
        var reports = _reports.ActiveReports(authority);
        bool stale = now - current.SampledAt > ReportLifetime ||
            work.Running > 0 && (reports.IsEmpty ? now - current.StartedAt > ReportLifetime :
                reports.Any(report => now - report.At > ReportLifetime));
        DashboardMediaActivity? activity = capture switch
        {
            DashboardCaptureState.Paused => new(DashboardMediaPhase.Paused),
            DashboardCaptureState.Off => new(DashboardMediaPhase.Idle),
            _ when work.Activity is { Phase: DashboardMediaPhase.Receiving } receiving =>
                receiving with { LastDataAt = samples.LastDataAt },
            _ => work.Activity,
        };
        return work with
        {
            Activity = activity, BytesPerSecond = samples.BytesPerSecond, SampledAt = current.SampledAt, ReportsStale = stale,
            UncommittedBytes = reports.Where(report => now - report.At <= ReportLifetime).Sum(report => (long)report.UncommittedBytes),
        };
    }

    internal void Refresh()
    {
        long revision = archive.DownloadRevision;
        var next = archive.ReadTelegramWorkspaces().Take(WorkspaceLimit).ToImmutableDictionary(workspace => workspace,
            workspace => archive.ReadDownloadWork(workspace, AccountLimit));
        var now = clock.GetUtcNow();
        var refreshBy = now.AddSeconds(10);
        foreach (var work in next.Values.SelectMany(workspace => workspace.Values))
            if (work.Activity?.RetryAt is { } due && due > now && due < refreshBy)
                refreshBy = due;
        Volatile.Write(ref _snapshot, new(next, now, Volatile.Read(ref _snapshot)?.StartedAt ?? now, revision, refreshBy));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var current = Volatile.Read(ref _snapshot);
                    if (current is null || current.Revision != archive.DownloadRevision || clock.GetUtcNow() >= current.RefreshBy)
                        Refresh();
                }
                catch (Exception error) when (error is DbException or IOException)
                {
                    // Retain the last snapshot and let its timestamp expose a stale source.
                }
                await Task.Delay(RefreshInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private sealed record Snapshot(IReadOnlyDictionary<long, IReadOnlyDictionary<long, DashboardMediaWork>> Work, DateTimeOffset SampledAt, DateTimeOffset StartedAt, long Revision, DateTimeOffset RefreshBy);
}
