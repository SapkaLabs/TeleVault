using System.Diagnostics;
using System.Globalization;
using TeleVault.Application;
using TeleVault.Platform.Windows;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private static async Task<int> RunServiceContractAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var root = Directory.CreateTempSubdirectory("TeleVault-service-contract-");
        try
        {
            var profile = new LocalArchive(Path.Combine(root.FullName, "profile"), new DpapiSecretProtector(),
                new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
            var clock = new ReportClock();
            using (var mounted = profile.Open())
            {
                var archive = mounted.Metadata;
                SeedOwnMessagePreview(archive);
                var scope = archive.ReadTelegramSetup(1).Accounts.Single().Scope;
                var authority = archive.ReadTelegramLivePlan(scope)!.Authority;
                var chat = new TelegramPeer(TelegramPeerKind.Group, 555);
                var original = new CapturedMedia(CapturedMediaKind.Document, 2001, "application/octet-stream", "synthetic.bin", 512, [1]);
                var observation = new MessageObservation(chat, 200, new(0, 201), [1], new PresentMessage("Synthetic transfer", [original]));
                var receipt = archive.ReadLiveResume(scope).Receipt;
                Require(archive.CommitLive(new(authority, receipt, Guid.NewGuid(), null, [observation])) == CaptureCommit.Committed);
                var transfer = archive.TryClaimMediaTransfer(authority, long.MaxValue)!;
                var attempt = new MediaAgentAttempt(authority, transfer.Claim.JobId, transfer.Claim.AttemptId);
                var service = new DownloadService(archive, clock, new RecentMediaDownloads(clock));
                var reader = new ReaderOperations(archive, mounted.BinaryStore, "synthetic", "", downloadService: service);
                var access = new OwnerBrowserAccess(1, clock, archive.ReadWorkspaceAccess);
                var principal = access.ResolvePrincipal(access.IssueGrant());
                DashboardMediaWork Read() => reader.Dashboard(principal, 1).Accounts.Single().Media!;

                Require(service.Begin(attempt));
                service.Refresh();
                Require(Read() is { Running: 1, Verified: 0 });
                Require(await ReportAsync(service, new(attempt, 1, MediaAgentStage.Received, 128), timeout.Token) == 1);
                Require(Read() is { UncommittedBytes: 128, ReportsStale: false, Verified: 0, Activity.Received: 0 });
                clock.Now += TimeSpan.FromSeconds(31);
                service.Refresh();
                Require(Read() is { UncommittedBytes: 0, ReportsStale: true, Verified: 0 });
                Require(await ReportAsync(service, new(attempt, 2, MediaAgentStage.Received, 256), timeout.Token) == 1);
                Require(Read() is { UncommittedBytes: 256, ReportsStale: false });
                Require(await ReportAsync(service, new(attempt, 1, MediaAgentStage.Received, 32), timeout.Token) == 0);
                Require(await ReportAsync(service, new(attempt, 3, MediaAgentStage.Committed, 256), timeout.Token) == 0);
                Require(await ReportAsync(service, new(attempt, 3, MediaAgentStage.Finished), timeout.Token) == 1);
                Require(Read() is { UncommittedBytes: 0, Verified: 0, BytesPerSecond: 0 });

                var bytes = new byte[512];
                var chunk = MediaChunk.FromBytes(0, bytes);
                mounted.BinaryStore.Stage(transfer.Prefix.Key, chunk, bytes);
                Require(archive.TryCommitMediaChunk(transfer, chunk, complete: true, [1]));
                var downloader = new ArchiveMediaDownloader(archive, mounted.BinaryStore, downloadService: service);
                for (int turn = 0; turn < 3; turn++)
                    Require(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority,
                        new SyntheticSource(scope.AccountId)));
                service.Refresh();
                Require(Read() is { Running: 0, Verified: 1, ReportsStale: false });
                Require(await ReportAsync(service, new(attempt, 4, MediaAgentStage.Received, 32), timeout.Token) == 0);
            }

            using (var reopened = profile.Open())
            {
                var restored = new DownloadService(reopened.Metadata, clock, new RecentMediaDownloads(clock));
                restored.Refresh();
                var scope = reopened.Metadata.ReadTelegramSetup(1).Accounts.Single().Scope;
                var authority = reopened.Metadata.ReadTelegramLivePlan(scope)!.Authority;
                Require(restored.Read(authority, DashboardCaptureState.Receiving) is { Verified: 1, Running: 0 });
            }
            Console.WriteLine("Synthetic agent progress, disconnect, reconnection, stale fences and archive restart passed.");
            return 0;
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<int> RunMediaAgentAsync(string[] input)
    {
        if (input.Length != 10 || input.Any(value => !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return 2;
        long[] fields = input.Select(value => long.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var authority = new LiveCaptureAuthority(new(fields[0], fields[1]), fields[2], fields[3], fields[4]);
        var attempt = new MediaAgentAttempt(authority, fields[5], fields[6]);
        var report = new MediaAgentReport(attempt, fields[7], (MediaAgentStage)fields[8], checked((int)fields[9]));
        await MediaAgentReportStream.WriteAsync(Console.OpenStandardOutput(), report, CancellationToken.None);
        return 0;
    }

    private static async Task<int> ReportAsync(DownloadService service, MediaAgentReport report, CancellationToken cancellation)
    {
        string executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("media-agent");
        var (authority, job, attempt) = report.Attempt;
        long[] fields = [authority.Scope.WorkspaceId, authority.Scope.AccountId, authority.Generation, authority.PolicyRevision,
            authority.ControlRevision, job, attempt, report.Sequence, (int)report.Stage, report.Bytes];
        foreach (var field in fields)
            start.ArgumentList.Add(field.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The synthetic agent did not start.");
        try
        {
            int accepted = await MediaAgentReportStream.ReceiveAsync(process.StandardOutput.BaseStream, service, cancellation);
            await process.WaitForExitAsync(cancellation);
            Require(process.ExitCode == 0);
            return accepted;
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    private static void Require(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition)
            throw new InvalidOperationException(expression);
    }

    private sealed class ReportClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
