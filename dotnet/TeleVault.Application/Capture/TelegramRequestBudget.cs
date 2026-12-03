namespace TeleVault.Worker.Telegram;

internal sealed class TelegramCaptureRequestTimeoutException() : TimeoutException("A Telegram capture request timed out.");

/// <summary>Bounds remote waits without detaching the application code that owns archive claims.</summary>
internal readonly record struct TelegramRequestBudget(TimeSpan Timeout, TimeProvider Clock, CancellationToken Lifetime,
    Action? BeforeRequest = null)
{
    internal async Task<T> ReadAsync<T>(Func<Task<T>> read)
    {
        Lifetime.ThrowIfCancellationRequested();
        BeforeRequest?.Invoke();
        var request = read();
        await WaitAsync(request);
        return await request;
    }

    internal async Task RunAsync(Func<Task> run)
    {
        Lifetime.ThrowIfCancellationRequested();
        BeforeRequest?.Invoke();
        await WaitAsync(run());
    }

    private async Task WaitAsync(Task request)
    {
        if (Clock is null)
        {
            await request;
            return;
        }

        using var deadline = new CancellationTokenSource(Timeout, Clock);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, deadline.Token);
        try
        {
            await request.WaitAsync(wait.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !Lifetime.IsCancellationRequested)
        {
            Observe(request);
            throw new TelegramCaptureRequestTimeoutException();
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
            Observe(request);
            throw;
        }
        Lifetime.ThrowIfCancellationRequested();
    }

    internal static void Observe(Task task) => _ = task.ContinueWith(failed => _ = failed.Exception,
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
