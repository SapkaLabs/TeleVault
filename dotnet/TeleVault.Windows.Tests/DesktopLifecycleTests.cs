using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Desktop;
using TeleVault.Platform;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class DesktopLifecycleTests
{
    [TestMethod]
    public async Task StartAndStopRetainTheArchiveAndCloseBrowserAccess()
    {
        var service = new Service();
        var archive = new Archive();
        await using var lifecycle = new DesktopLifecycle(service, archive);

        for (int run = 0; run < 2; run++)
        {
            Assert.IsTrue(await lifecycle.StartAsync());
            Assert.AreEqual(DesktopPhase.Started, lifecycle.Phase);
            Assert.IsTrue(lifecycle.CanOpenBrowser);
            Assert.IsFalse(await lifecycle.StartAsync());
            Assert.IsTrue(await lifecycle.StopAsync());
            Assert.AreEqual(DesktopPhase.Stopped, lifecycle.Phase);
            Assert.IsFalse(lifecycle.CanOpenBrowser);
            Assert.IsTrue(lifecycle.CanChangeFolder);
            Assert.AreEqual(archive.SelectedDirectory, lifecycle.SelectedFolder);
        }
        Assert.AreEqual(2, service.Starts);
        Assert.AreEqual(2, service.Stops);
    }

    [TestMethod]
    public async Task ConfirmedMoveDrainsBeforeCopyAndLeavesServiceStopped()
    {
        var service = new Service();
        var archive = new Archive { BeforeMove = () => Assert.IsFalse(service.Running) };
        await using var lifecycle = new DesktopLifecycle(service, archive);
        Assert.IsTrue(await lifecycle.StartAsync());
        Assert.IsTrue(await lifecycle.MoveAsync("moved", new Progress<ArchiveMovePhase>()));
        Assert.AreEqual(DesktopPhase.Stopped, lifecycle.Phase);
        Assert.AreEqual("moved", lifecycle.SelectedFolder);
        Assert.IsFalse(lifecycle.CanOpenBrowser);
        Assert.IsTrue(await lifecycle.StartAsync());
        Assert.AreEqual("moved", lifecycle.SelectedFolder);
    }

    [TestMethod]
    public async Task StartupFailureAllowsRetryAndUnsafeShutdownCannotRestart()
    {
        var service = new Service { StartError = new IOException("Synthetic startup failure") };
        await using var lifecycle = new DesktopLifecycle(service, new Archive());
        Assert.IsFalse(await lifecycle.StartAsync());
        Assert.IsTrue(lifecycle.CanStartOrStop);
        StringAssert.Contains(lifecycle.Status, "retry");

        service.StartError = null;
        Assert.IsTrue(await lifecycle.StartAsync());
        service.FailStop = true;
        Assert.IsFalse(await lifecycle.StopAsync());
        Assert.AreEqual(DesktopPhase.Unsafe, lifecycle.Phase);
        Assert.IsTrue(lifecycle.ControlledFatal);
        Assert.IsFalse(await lifecycle.StartAsync());
        Assert.IsTrue(await lifecycle.ExitAsync());
    }

    [TestMethod]
    public async Task EndSessionCancelsAnInFlightStartAndWaitsForCleanup()
    {
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new Service
        {
            OnStart = async cancellation =>
            {
                admitted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }
        };
        var lifecycle = new DesktopLifecycle(service, new Archive());
        Task<bool> start = lifecycle.StartAsync();
        await admitted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task end = lifecycle.EndSessionAsync();
        Assert.AreSame(end, lifecycle.EndSessionAsync());
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => end.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(await start);
        Assert.AreEqual(DesktopPhase.Ending, lifecycle.Phase);
        Assert.AreEqual(1, service.Disposals);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => lifecycle.DisposeAsync().AsTask());
    }

    private sealed class Archive : IArchiveLocation
    {
        public Action? BeforeMove { get; init; }
        public string SelectedDirectory { get; private set; } = "original";

        public void MoveArchive(string destination, IProgress<ArchiveMovePhase> progress, CancellationToken cancellationToken)
        {
            BeforeMove?.Invoke();
            SelectedDirectory = destination;
        }

        public void CopyArchive(string destination, bool select) => throw new NotSupportedException();
        public void RestoreArchive(string sourceDirectory, string destination) => throw new NotSupportedException();
    }

    private sealed class Service : IDesktopService
    {
        public bool UnsafeToRestart { get; private set; }
        public bool Running { get; private set; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int Disposals { get; private set; }
        public Exception? StartError { get; set; }
        public bool FailStop { get; set; }
        public Func<CancellationToken, Task>? OnStart { get; init; }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (StartError is not null)
                throw StartError;
            if (OnStart is not null)
                await OnStart(cancellationToken);
            Running = true;
            Starts++;
        }

        public Task StopAsync()
        {
            Running = false;
            Stops++;
            if (FailStop)
            {
                UnsafeToRestart = true;
                throw new IOException("Synthetic shutdown failure");
            }
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }
}
