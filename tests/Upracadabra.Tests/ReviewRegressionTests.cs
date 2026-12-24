using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class ReviewRegressionTests
{
    private static InstalledApp App(string id) => new(id, id, "Publisher", "1.0", "x64", "user", "", ["fixture"]);
    private static CatalogResult Result => new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture");
    private static AppSnapshot Saved => new([new(App("saved"), Result, AppStatus.Unmatched, false)], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true);

    [Fact] public async Task RestoredCacheSurvivesFirstInventoryFailure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Upracadabra-tests-" + Guid.NewGuid());
        try
        {
            var cache = new SnapshotCache(directory); await cache.SaveAsync(Saved, CancellationToken.None);
            var vm = new MainWindowViewModel(new RefreshCoordinator(new Reader(_ => throw new UnauthorizedAccessException()), new Resolver((_, _) => Task.FromResult(Result))), cache) { UpdatesOnly=false };
            await vm.InitializeAsync();
            Assert.Equal("saved", Assert.Single(vm.VisibleApps).Installed.Identity);
            Assert.True(vm.VisibleApps[0].IsStale); Assert.NotEmpty(vm.CoverageWarnings);
            Assert.Single((await cache.LoadAsync(CancellationToken.None))!.Rows);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact] public async Task CancellationSettlesWhileProviderBlocksBeforeReturningTask()
    {
        using var release = new ManualResetEventSlim(); using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Reader(_ => Task.FromResult(new InventorySnapshot([App("a")], [], DateTimeOffset.UtcNow))),
            new Resolver((_, _) => { started.SetResult(); release.Wait(); return Task.FromResult(Result); }));
        var run = coordinator.RefreshAsync(cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally { release.Set(); try { await run; } catch (OperationCanceledException) { } }
    }

    [Fact] public async Task TimedOutUnderlyingWorkKeepsItsSlotAcrossRefreshes()
    {
        var clock = new ManualClock(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int active = 0, maximum = 0;
        var reader = new Reader(_ => Task.FromResult(new InventorySnapshot(Enumerable.Range(0, 8).Select(x => App(x.ToString())).ToList(), [], DateTimeOffset.UtcNow)));
        var coordinator = new RefreshCoordinator(reader, new Resolver(async (_, _) =>
        {
            var count = Interlocked.Increment(ref active); lock (started) maximum = Math.Max(maximum, count);
            if (count >= 4) started.TrySetResult(); await release.Task; Interlocked.Decrement(ref active); return Result;
        }), timeProvider: clock);
        using var cancel = new CancellationTokenSource(); var run = coordinator.RefreshAsync(cancel.Token);
        Task<AppSnapshot>? next = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); clock.Advance(TimeSpan.FromSeconds(31));
            await Task.Delay(100); next = coordinator.RefreshAsync(cancel.Token); await Task.Delay(100);
            Assert.Equal(4, maximum);
        }
        finally
        {
            cancel.Cancel(); release.TrySetResult();
            foreach (var task in new[] { run, next }.OfType<Task<AppSnapshot>>()) try { await task; } catch (OperationCanceledException) { }
        }
    }
    [Fact] public async Task OperationBudgetSettlesWhileProviderBlocksBeforeReturningTask()
    {
        using var release = new ManualResetEventSlim(); var clock = new ManualClock(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Reader(_ => Task.FromResult(new InventorySnapshot([App("a")], [], DateTimeOffset.UtcNow))), new Resolver((_, _) => { started.SetResult(); release.Wait(); return Task.FromResult(Result); }), timeProvider: clock);
        var run = coordinator.RefreshAsync(CancellationToken.None);
        try { await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); clock.Advance(TimeSpan.FromSeconds(31)); Assert.Equal(AppStatus.CheckFailed, Assert.Single((await run.WaitAsync(TimeSpan.FromSeconds(1))).Rows).Status); }
        finally { release.Set(); }
    }

    [Fact] public async Task CompleteEmptyInventoryRemovesOldRowsEvenWhenCatalogTimesOut()
    {
        var clock = new ManualClock(); var count = 0; var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(_ => Task.FromResult(new InventorySnapshot(Interlocked.Increment(ref count) == 1 ? [App("old")] : [], [], DateTimeOffset.UtcNow)));
        var coordinator = new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result)), new(OperationBudget: TimeSpan.FromSeconds(240)), clock,
            _ => { if (count == 1) return Task.CompletedTask; started.SetResult(); return new TaskCompletionSource().Task; });
        await coordinator.RefreshAsync(CancellationToken.None);
        var run = coordinator.RefreshAsync(CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); clock.Advance(TimeSpan.FromSeconds(121));
        var snapshot = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(snapshot.Rows);
        Assert.Contains("The scan timed out. Some apps couldn’t be checked. Select Check now to try again.", snapshot.CoverageWarnings);
    }

    [Fact] public async Task SuccessfulSaveClearsLoadWarningEvenIfAnotherSourceWasUnavailable()
    {
        var directory = Directory.CreateTempSubdirectory("inventory-recovery-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "snapshot.json"), "{broken");
            var cache = new SnapshotCache(directory.FullName);
            var reader = new Reader(_ => Task.FromResult(new InventorySnapshot([App("replacement")], ["One source unavailable"], DateTimeOffset.UtcNow)));
            var vm = new MainWindowViewModel(new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result))), cache);
            await vm.InitializeAsync();
            Assert.Contains("One source unavailable", vm.CoverageWarnings);
            Assert.DoesNotContain(vm.CoverageWarnings, warning => warning.Contains("Saved inventory"));
            Assert.Null(cache.LastLoadIssue);
            var result = await cache.LoadAsync(default);
            Assert.False(result!.Complete);
            Assert.Equal("replacement", Assert.Single(result.Rows).Installed.Identity);
        }
        finally { directory.Delete(true); }
    }

    [Fact] public async Task InvalidSavedWarningCannotInterruptStartup()
    {
        var directory = Directory.CreateTempSubdirectory("upr-cache-");
        try
        {
            var cache = new SnapshotCache(directory.FullName);
            await cache.SaveAsync(Saved with { CoverageWarnings = [null!] }, default);
            Assert.Null(await cache.LoadAsync(default));
            Assert.NotNull(cache.LastLoadIssue);
        }
        finally { directory.Delete(true); }
    }

    [Fact] public async Task CorruptSavedInventoryExplainsRecoveryAfterFailedRefresh()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Upracadabra-tests-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "snapshot.json"), "{broken");
            var vm = new MainWindowViewModel(new RefreshCoordinator(new Reader(_ => throw new UnauthorizedAccessException()), new Resolver((_, _) => Task.FromResult(Result))), new SnapshotCache(directory));
            await vm.InitializeAsync(); Assert.Contains(vm.CoverageWarnings, x => x.Contains("Saved inventory"));
            Assert.Equal("{broken", await File.ReadAllTextAsync(Path.Combine(directory, "snapshot.json")));
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact] public async Task PartialInventoryFinishedBeforeTimeoutKeepsItsNewerObservedVersion()
    {
        var clock = new ManualClock(); var count = 0; var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(_ => Task.FromResult(Interlocked.Increment(ref count) == 1 ? new InventorySnapshot([App("a"), App("b")], [], DateTimeOffset.UtcNow) : new InventorySnapshot([App("a") with { InstalledVersion = "2.0" }], ["one source denied"], DateTimeOffset.UtcNow)));
        var coordinator = new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result)), new(OperationBudget: TimeSpan.FromSeconds(240)), clock, _ => { if (count == 1) return Task.CompletedTask; started.SetResult(); return new TaskCompletionSource().Task; });
        await coordinator.RefreshAsync(CancellationToken.None); var run = coordinator.RefreshAsync(CancellationToken.None); await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); clock.Advance(TimeSpan.FromSeconds(121));
        var snapshot = await run.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Equal("2.0", snapshot.Rows.Single(row => row.Installed.Identity == "a").Installed.InstalledVersion); Assert.Equal(AppStatus.CheckFailed, snapshot.Rows.Single(row => row.Installed.Identity == "b").Status);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void UnknownVersionsStayInLastGroupInBothDirections(bool descending)
    {
        var rows = new[] { "1.9", "1.10", "", "unknown", "custom-build" }.Select(v => new AppRow(App(v) with { InstalledVersion = v }, Result, AppStatus.Unmatched, false)).ToList();
        var vm = new MainWindowViewModel(new RefreshCoordinator(new Reader(_ => throw new InvalidOperationException()), new Resolver((_, _) => Task.FromResult(Result)))) { UpdatesOnly=false };
        vm.ShowAdditionalApps=true; vm.SetSnapshot(Saved with { Rows = rows }); vm.SetSort(AppSortColumn.InstalledVersion, descending);
        Assert.Equal(descending ? new[] { "1.10", "1.9" } : new[] { "1.9", "1.10" }, vm.VisibleApps.Take(2).Select(x => x.Installed.InstalledVersion));
        Assert.All(vm.VisibleApps.Skip(2), row => Assert.DoesNotContain(row.Installed.InstalledVersion, new[] { "1.9", "1.10" }));
    }
    private sealed class Reader(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => read(ct); }
    private sealed class Resolver(Func<InstalledApp, CancellationToken, Task<CatalogResult>> resolve) : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => resolve(app, ct); }
}
