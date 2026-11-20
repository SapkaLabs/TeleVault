using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class ArchiveWorkerHostTests
{
    [TestMethod]
    public async Task StopDrainsBeforeAllowingAnotherRun()
    {
        var runs = new List<SyntheticRun>();
        await using var worker = new ArchiveWorkerHost(services => services.AddHostedService(_ =>
        {
            var run = new SyntheticRun();
            runs.Add(run);
            return run;
        }));

        await Task.WhenAll(worker.StartAsync(), worker.StartAsync());
        Assert.HasCount(1, runs);
        SyntheticRun first = runs[0];
        Task stop = worker.StopAsync();
        Task restart = worker.StartAsync();

        try
        {
            await first.Stopping.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(stop.IsCompleted);
            Assert.IsFalse(restart.IsCompleted);
        }
        finally
        {
            first.FinishWork.TrySetResult();
        }

        await stop;
        await restart;
        Assert.HasCount(2, runs);
        Assert.IsTrue(first.Drained);
        Assert.IsTrue(first.Disposed);

        runs[1].FinishWork.SetResult();
        await worker.StopAsync();
        Assert.IsTrue(runs[1].Drained);
        Assert.IsTrue(runs[1].Disposed);
    }

    [TestMethod]
    public async Task FailedDrainDisposesRunAndPreventsRestart()
    {
        var run = new SyntheticRun();
        await using var worker = new ArchiveWorkerHost(services => services.AddHostedService(_ => run));

        await worker.StartAsync();
        run.FinishWork.SetException(new IOException("Synthetic drain failure"));

        await Assert.ThrowsExactlyAsync<IOException>(() => worker.StopAsync());
        Assert.IsTrue(run.Disposed);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => worker.StartAsync());
    }

    private sealed class SyntheticRun : IHostedService, IDisposable
    {
        public TaskCompletionSource Stopping { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FinishWork { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Drained { get; private set; }
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            Stopping.TrySetResult();
            await FinishWork.Task.WaitAsync(cancellationToken);
            Drained = true;
        }

        public void Dispose() => Disposed = true;
    }
}
