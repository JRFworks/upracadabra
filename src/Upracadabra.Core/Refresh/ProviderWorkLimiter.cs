namespace Upracadabra.Core.Refresh;

// One shared gate covers actual inventory and catalog work, including work whose caller stopped waiting.
public sealed class ProviderWorkLimiter(int concurrency = 4)
{
    private readonly SemaphoreSlim slots = new(Math.Max(1, concurrency));
    public async Task<T> InvokeAsync<T>(Func<CancellationToken, Task<T>> provider, CancellationToken cancellationToken,
        TimeSpan budget, TimeProvider clock)
    {
        using var deadline = new CancellationTokenSource(budget, clock);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        await slots.WaitAsync(operation.Token);
        var token = operation.Token;
        var work = Task.Run(async () =>
        {
            try { token.ThrowIfCancellationRequested(); return await provider(token); }
            finally { slots.Release(); }
        }, CancellationToken.None);
        _ = work.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await work.WaitAsync(operation.Token);
    }
}
