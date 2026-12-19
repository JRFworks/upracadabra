namespace Upracadabra.Core.Providers;

// An uncooperative operation owns both slots until its actual task settles.
// A single provider may own only one global slot across all installed instances.
internal sealed class ProviderObservationWork(IEnumerable<string> providerIds)
{
    private readonly IReadOnlyDictionary<string, SemaphoreSlim> providers = providerIds.Distinct(StringComparer.Ordinal)
        .ToDictionary(id => id, _ => new SemaphoreSlim(1, 1), StringComparer.Ordinal);
    private readonly SemaphoreSlim global = new(2, 2);
    public async Task<T> InvokeAsync<T>(string providerId, Func<CancellationToken, Task<T>> provider,
        CancellationToken cancellationToken, TimeSpan budget, TimeProvider clock)
    {
        var specific = providers[providerId];
        using var deadline = new CancellationTokenSource(budget, clock);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var token = operation.Token;
        var work = Task.Run(async () => {
            var providerHeld = false; var globalHeld = false;
            try
            {
                await specific.WaitAsync(token); providerHeld = true;
                await global.WaitAsync(token); globalHeld = true;
                token.ThrowIfCancellationRequested(); return await provider(token);
            }
            finally { if (globalHeld) global.Release(); if (providerHeld) specific.Release(); }
        }, CancellationToken.None);
        _ = work.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await work.WaitAsync(token);
    }
}
