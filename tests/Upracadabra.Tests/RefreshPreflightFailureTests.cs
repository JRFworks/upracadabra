using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class RefreshPreflightFailureTests
{
    [Theory]
    [InlineData("eligible", true)]
    [InlineData("stale", false)]
    [InlineData("paused", false)]
    public async Task ThrowingPreflightRetainsFactsAndActionPolicyWithVisibleRetryAttention(string priorState, bool eligible)
    {
        var row = BatchElevationTests.Review().Row;
        if (priorState == "stale") row = row with { IsStale = true, Status = AppStatus.NotChecked };
        var checkedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var snapshot = new AppSnapshot([row], [], checkedAt, checkedAt, true);
        var dependency = new Dependency(); var inventory = new Inventory(row.Installed);
        var directory = Path.Combine(Path.GetTempPath(), "upracadabra-task10-preflight-" + Guid.NewGuid().ToString("N"));
        var cache = new SnapshotCache(directory); await cache.SaveAsync(snapshot, default);
        var cachePath = Path.Combine(directory, "snapshot.json"); var bytes = await File.ReadAllBytesAsync(cachePath);
        var cacheWriteTime = File.GetLastWriteTimeUtc(cachePath);
        var cacheGate = (SemaphoreSlim)typeof(SnapshotCache).GetField("writes", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(cache)!;
        var vm = new MainWindowViewModel(new RefreshCoordinator(inventory, new Resolver(row.Catalog)), cache, dependency: dependency) { UpdatesOnly = false };
        vm.SetSnapshot(snapshot);
        if (priorState == "paused")
        {
            dependency.Result.SetResult(new(true, "Waiting for App Installer registration.", []));
            await vm.CheckDependencyAsync(); dependency.Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        else Assert.Empty(vm.CoverageWarnings);
        var priorRow = Assert.Single(vm.VisibleApps);
        Assert.Equal(eligible, vm.CanApplyUpdate(priorRow));
        var publications = 0; var operationEnds = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.LastCheckedAt)) publications++;
            if (e.PropertyName == nameof(vm.RefreshOperationActive) && !vm.RefreshOperationActive) operationEnds++;
        };
        await cacheGate.WaitAsync();
        try
        {
            var refresh = vm.RefreshAsync(); Assert.True(vm.RefreshOperationActive); Assert.False(vm.CanApplyUpdate(priorRow));
            dependency.Result.SetException(new IOException("Synthetic preflight failure"));
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, inventory.Calls); Assert.Equal(0, publications); Assert.Equal(checkedAt, vm.LastCheckedAt);
            Assert.Same(priorRow, Assert.Single(vm.VisibleApps));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(cachePath)); Assert.Equal(cacheWriteTime, File.GetLastWriteTimeUtc(cachePath));
            Assert.Single(Directory.GetFiles(directory)); // No cache temp write was started while its gate was held.
            Assert.False(vm.RefreshOperationActive); Assert.False(vm.IsRefreshing); Assert.False(vm.CanCancelRefresh); Assert.Equal(1, operationEnds);
            Assert.Equal(priorState == "paused", vm.NativeReadsPaused); Assert.Equal(eligible, vm.CanApplyUpdate(priorRow));
            var attention = Assert.Single(vm.CoverageWarnings);
            Assert.Contains("App Installer registration could not be checked", attention);
            Assert.Contains("Previous information is retained", attention); Assert.Contains("Select Check now to try again", attention);
            vm.ReevaluateFreshness(); Assert.Contains(attention, vm.CoverageWarnings);
        }
        finally { cacheGate.Release(); vm.StopDependencyChecks(); }
    }

    [Fact]
    public async Task HealthyRefreshClearsPreflightFailureAndPublishesFreshFacts()
    {
        var row = BatchElevationTests.Review().Row; var dependency = new Dependency(); var inventory = new Inventory(row.Installed);
        var checkedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var vm = new MainWindowViewModel(new RefreshCoordinator(inventory, new Resolver(row.Catalog)), dependency: dependency) { UpdatesOnly = false };
        vm.SetSnapshot(new([row], [], checkedAt, checkedAt, true));
        try
        {
            var failed = vm.RefreshAsync(); dependency.Result.SetException(new IOException("Synthetic preflight failure")); await failed;
            var attention = Assert.Single(vm.CoverageWarnings); Assert.Contains("Select Check now to try again", attention); Assert.Equal(0, inventory.Calls);
            dependency.Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var retry = vm.RefreshAsync(); Assert.True(vm.RefreshOperationActive); Assert.Contains(attention, vm.CoverageWarnings);
            dependency.Result.SetResult(new(false, "Ready", [])); await retry.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, inventory.Calls); Assert.Empty(vm.CoverageWarnings); Assert.False(vm.RefreshOperationActive);
            Assert.True(vm.LastCheckedAt > checkedAt); Assert.Equal("Refresh complete", vm.RefreshMessage);
            Assert.True(vm.CanApplyUpdate(Assert.Single(vm.VisibleApps)));
        }
        finally { vm.StopDependencyChecks(); }
    }

    private sealed class Dependency : IDependencyReconciliation
    {
        public TaskCompletionSource<DependencyReconciliationState> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DependencyReconciliationState> CheckAsync(CancellationToken token) => Result.Task;
    }
    private sealed class Inventory(InstalledApp app) : IInventoryReader
    {
        public int Calls;
        public Task<InventorySnapshot> ReadAsync(CancellationToken token) { Calls++; return Task.FromResult(new InventorySnapshot([app], [], DateTimeOffset.UtcNow)); }
    }
    private sealed class Resolver(CatalogResult catalog) : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) => Task.FromResult(catalog with
        { CheckedAt = DateTimeOffset.UtcNow, InstalledCopy = NativeScanFixture.Copy(app, catalog.Latest!) });
    }
}
