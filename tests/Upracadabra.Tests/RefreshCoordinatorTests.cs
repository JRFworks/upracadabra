using Upracadabra.Core.Refresh;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public class RefreshCoordinatorTests
{
    private static InstalledApp App(string identity) => new(identity, identity, "Publisher", "1.0", "x64", "user", "", ["fixture"]);
    private static CatalogResult Result => new(MatchConfidence.High, CheckOutcome.Success, new("source", "Example.App", "1.0", "", "x64", "exe", null), VersionRelation.Equal, DateTimeOffset.UtcNow, "fixture");
    [Fact] public async Task LimitsMetadataToFourConcurrentCalls()
    {
        var active = 0; var maximum = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new Resolver(async (_, _) => { var count = Interlocked.Increment(ref active); lock (started) maximum = Math.Max(maximum, count); if (count == 4) started.TrySetResult(); await release.Task; Interlocked.Decrement(ref active); return Result; });
        var coordinator = new RefreshCoordinator(new Inventory(Enumerable.Range(0, 12).Select(x => App(x.ToString())).ToList()), resolver);
        var run = coordinator.RefreshAsync(CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); release.SetResult();
        await run; Assert.Equal(4, maximum);
    }
    [Fact] public async Task CancelledOldRunCannotOverwriteNewRun()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var coordinator = new RefreshCoordinator(new Inventory([App("a")]), new Resolver(async (_, _) => { if (Interlocked.Increment(ref calls) == 1) { firstStarted.SetResult(); await firstRelease.Task; } return Result; }));
        var old = coordinator.RefreshAsync(CancellationToken.None); await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var current = await coordinator.RefreshAsync(CancellationToken.None); firstRelease.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        Assert.Same(current, coordinator.CommittedSnapshot);
    }
    [Fact] public async Task CancelRetainsPreviousCommittedSnapshot()
    {
        var coordinator = new RefreshCoordinator(new Inventory([App("a")]), new Resolver((_, _) => Task.FromResult(Result)));
        var previous = await coordinator.RefreshAsync(CancellationToken.None);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RefreshAsync(cancelled.Token));
        Assert.Same(previous, coordinator.CommittedSnapshot);
    }
    [Fact] public async Task DuplicateInventoryIsCoalescedBeforeLookup()
    {
        var calls = 0; var coordinator = new RefreshCoordinator(new Inventory([App("a"), App("a")]), new Resolver((_, _) => { calls++; return Task.FromResult(Result); }));
        Assert.Single((await coordinator.RefreshAsync(CancellationToken.None)).Rows); Assert.Equal(1, calls);
    }
    [Fact] public async Task OperationTimeoutProducesFailedRow()
    {
        var never = new TaskCompletionSource<CatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Inventory([App("a")]), new Resolver((_, _) => never.Task), new(OperationBudget: TimeSpan.FromMilliseconds(20)));
        var row = Assert.Single((await coordinator.RefreshAsync(CancellationToken.None)).Rows);
        Assert.Equal(AppStatus.CheckFailed, row.Status); Assert.True(row.IsStale);
    }
    [Fact] public async Task TotalTimeoutCommitsLabelledPartialSnapshot()
    {
        var never = new TaskCompletionSource<CatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Inventory([App("a")]), new Resolver((_, _) => never.Task), new(OperationBudget: TimeSpan.FromSeconds(10), TotalBudget: TimeSpan.FromMilliseconds(20)));
        var snapshot = await coordinator.RefreshAsync(CancellationToken.None);
        Assert.False(snapshot.Complete); Assert.Contains(snapshot.CoverageWarnings, x => x.Contains("timed out") && x.Contains("Check now")); Assert.Single(snapshot.Rows);
    }
    [Fact] public async Task FailedInventoryKeepsPreviousRowsAndCoverage()
    {
        var reader = new Inventory([App("a")]); var coordinator = new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result)));
        await coordinator.RefreshAsync(CancellationToken.None); reader.Apps = []; reader.Warnings = ["inventory unavailable"];
        var snapshot = await coordinator.RefreshAsync(CancellationToken.None);
        var row = Assert.Single(snapshot.Rows); Assert.Equal(AppStatus.CheckFailed, row.Status); Assert.True(row.IsStale); Assert.False(snapshot.Complete);
    }
    [Fact] public async Task SuccessfulInventoryRemovesDisappearedIdentityAndLink()
    {
        var reader = new Inventory([App("old")]); var coordinator = new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result with { Link = new(DownloadKind.Installer, new("https://example.invalid/installer.exe"), "fixture") })));
        await coordinator.RefreshAsync(CancellationToken.None); reader.Apps = [App("new")];
        var snapshot = await coordinator.RefreshAsync(CancellationToken.None); Assert.DoesNotContain(snapshot.Rows, x => x.Installed.Identity == "old");
    }
    [Fact] public async Task DefaultOperationBudgetIsThirtySecondsWithFakeClock()
    {
        var clock = new ManualClock(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource<CatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Inventory([App("a")]), new Resolver((_, _) => { started.SetResult(); return never.Task; }), timeProvider: clock);
        var run = coordinator.RefreshAsync(CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(29)); Assert.False(run.IsCompleted); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(AppStatus.CheckFailed, Assert.Single((await run.WaitAsync(TimeSpan.FromSeconds(3))).Rows).Status);
    }
    [Fact] public async Task DefaultTotalBudgetIsOneHundredTwentySecondsWithFakeClock()
    {
        var clock = new ManualClock(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource<InventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new WaitingInventory(started, never), new Resolver((_, _) => Task.FromResult(Result)), new(OperationBudget: TimeSpan.FromSeconds(240)), timeProvider: clock);
        var run = coordinator.RefreshAsync(CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(119)); Assert.False(run.IsCompleted); clock.Advance(TimeSpan.FromSeconds(2));
        var snapshot = await run.WaitAsync(TimeSpan.FromSeconds(3)); Assert.False(snapshot.Complete); Assert.Contains(snapshot.CoverageWarnings, x => x.Contains("timed out") && x.Contains("Check now"));
    }
    private sealed class WaitingInventory(TaskCompletionSource started, TaskCompletionSource<InventorySnapshot> never) : IInventoryReader
    { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) { started.SetResult(); return never.Task; } }
    private sealed class Inventory(IReadOnlyList<InstalledApp> apps) : IInventoryReader
    {
        public IReadOnlyList<InstalledApp> Apps = apps; public IReadOnlyList<string> Warnings = [];
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot(Apps, Warnings, DateTimeOffset.UtcNow));
    }
    private sealed class Resolver(Func<InstalledApp, CancellationToken, Task<CatalogResult>> resolve) : ICatalogResolver
    { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => resolve(app, ct); }
}
