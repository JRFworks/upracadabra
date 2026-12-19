using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Providers;
using Xunit;

namespace Upracadabra.Tests;

public sealed class RefreshCoalescingTests
{
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task PublicRequestsDuringRetryGapWaitForTheOwnersFreshPublication()
    {
        var row = BatchElevationTests.Review().Row;
        var gapEntered = Gate(); var releaseGap = Gate(); var secondEntered = Gate(); var releaseInventory = Gate();
        var calls = 0;
        var inventory = new Inventory(async token =>
        {
            if (Interlocked.Increment(ref calls) == 1) return Snapshot(row.Installed);
            secondEntered.TrySetResult();
            await releaseInventory.Task.WaitAsync(token);
            return Snapshot(row.Installed with { InstalledVersion = "2.0" });
        });
        var vm = new MainWindowViewModel(new RefreshCoordinator(inventory, new Resolver(row.Catalog)),
            reconciliationDelay: async (_, token) => { gapEntered.TrySetResult(); await releaseGap.Task.WaitAsync(token); }) { UpdatesOnly = false };
        vm.SetSnapshot(new([row], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        var owner = vm.RefreshAfterCompletedUpdatesAsync(Completed(row));
        try
        {
            await gapEntered.Task.WaitAsync(Timeout);
            var firstJoiner = vm.RefreshAsync(); var secondJoiner = vm.RefreshAsync();
            Assert.Same(owner, firstJoiner); Assert.Same(owner, secondJoiner);
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.False(firstJoiner.IsCompleted); Assert.False(secondJoiner.IsCompleted);
            Assert.True(vm.IsCompletionPending(row)); Assert.True(vm.RefreshOperationActive);
            releaseGap.TrySetResult();
            await secondEntered.Task.WaitAsync(Timeout);
            Assert.False(firstJoiner.IsCompleted); Assert.False(secondJoiner.IsCompleted);
            Assert.True(Assert.Single(vm.VisibleApps).IsStale);
            releaseInventory.TrySetResult();
            await Task.WhenAll(owner, firstJoiner, secondJoiner).WaitAsync(Timeout);
            Assert.Equal(2, calls); Assert.False(vm.RefreshOperationActive); Assert.False(vm.IsCompletionPending(row));
            var published = Assert.Single(vm.VisibleApps);
            Assert.Equal("2.0", published.Installed.InstalledVersion); Assert.False(published.IsStale);
            await vm.RefreshAsync().WaitAsync(Timeout);
            Assert.Equal(3, calls); Assert.False(vm.RefreshOperationActive);
        }
        finally
        {
            vm.CancelRefresh(); releaseGap.TrySetResult(); releaseInventory.TrySetResult();
            await owner.WaitAsync(Timeout); vm.StopDependencyChecks();
        }
    }

    [Fact]
    public async Task CancellingRetryGapReturnsAllJoinersWithoutAnotherScanOrLatePublication()
    {
        var row = BatchElevationTests.Review().Row;
        var gapEntered = Gate(); var releaseGap = Gate(); var releaseInventory = Gate(); var calls = 0;
        var vm = new MainWindowViewModel(new RefreshCoordinator(new Inventory(async token =>
        {
            if (Interlocked.Increment(ref calls) == 1) return Snapshot(row.Installed);
            await releaseInventory.Task.WaitAsync(token);
            return Snapshot(row.Installed with { InstalledVersion = "2.0" });
        }), new Resolver(row.Catalog)), reconciliationDelay: async (_, token) =>
        { gapEntered.TrySetResult(); await releaseGap.Task.WaitAsync(token); }) { UpdatesOnly = false };
        vm.SetSnapshot(new([row], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        var owner = vm.RefreshAfterCompletedUpdatesAsync(Completed(row));
        try
        {
            await gapEntered.Task.WaitAsync(Timeout);
            var firstJoiner = vm.RefreshAsync(); var secondJoiner = vm.RefreshAsync();
            Assert.Same(owner, firstJoiner); Assert.Same(owner, secondJoiner);
            vm.CancelRefresh(); vm.CancelRefresh();
            await Task.WhenAll(owner, firstJoiner, secondJoiner).WaitAsync(Timeout);
            releaseGap.TrySetResult(); releaseInventory.TrySetResult();
            Assert.Equal(1, calls); Assert.False(vm.RefreshOperationActive); Assert.True(vm.IsCompletionPending(row));
            Assert.Contains("cancelled", vm.RefreshMessage, StringComparison.OrdinalIgnoreCase);
            var retained = Assert.Single(vm.VisibleApps);
            Assert.Equal("1.0", retained.Installed.InstalledVersion); Assert.True(retained.IsStale); Assert.False(vm.CanApplyUpdate(retained));
            await vm.RefreshAsync().WaitAsync(Timeout);
            Assert.Equal(2, calls); Assert.False(vm.IsCompletionPending(row));
            Assert.Equal("2.0", Assert.Single(vm.VisibleApps).Installed.InstalledVersion);
        }
        finally
        {
            vm.CancelRefresh(); releaseGap.TrySetResult(); releaseInventory.TrySetResult();
            await owner.WaitAsync(Timeout); vm.StopDependencyChecks();
        }
    }

    [Theory]
    [InlineData(true, false)] [InlineData(false, false)]
    [InlineData(true, true)] [InlineData(false, true)]
    public async Task StandaloneRequestsCoalesceAcrossPreflightAndInventory(bool preflight, bool cancel)
    {
        var dependency = new Dependency(); var inventoryEntered = Gate(); var releaseInventory = Gate(); var calls = 0;
        if (!preflight) dependency.Ready.TrySetResult(new(false, "Ready", []));
        var vm = new MainWindowViewModel(new RefreshCoordinator(new Inventory(async token =>
        {
            Interlocked.Increment(ref calls); inventoryEntered.TrySetResult();
            await releaseInventory.Task.WaitAsync(token); return new([], [], DateTimeOffset.UtcNow);
        }), new Resolver(BatchElevationTests.Review().Row.Catalog)), dependency: dependency);
        var owner = vm.RefreshAsync();
        try
        {
            if (!preflight) await inventoryEntered.Task.WaitAsync(Timeout);
            var joiner = vm.RefreshAsync(); Assert.Same(owner, joiner); Assert.False(joiner.IsCompleted);
            Assert.Equal(preflight ? 0 : 1, calls); Assert.Equal(1, dependency.Calls);
            if (cancel) vm.CancelRefresh();
            dependency.Ready.TrySetResult(new(false, "Ready", [])); releaseInventory.TrySetResult();
            await Task.WhenAll(owner, joiner).WaitAsync(Timeout);
            Assert.Equal(cancel && preflight ? 0 : 1, calls); Assert.False(vm.RefreshOperationActive);
            var priorCalls = calls;
            await vm.RefreshAsync().WaitAsync(Timeout);
            Assert.Equal(priorCalls + 1, calls); Assert.False(vm.RefreshOperationActive);
        }
        finally
        {
            vm.CancelRefresh(); dependency.Ready.TrySetResult(new(false, "Ready", [])); releaseInventory.TrySetResult();
            await owner.WaitAsync(Timeout); vm.StopDependencyChecks();
        }
    }

    private static InventorySnapshot Snapshot(InstalledApp app) => new([app], [], DateTimeOffset.UtcNow);
    private static BatchUpdateResult Completed(AppRow row) => new([new(row, BatchItemDisposition.Updated, "Synthetic completion",
        new(true, "Synthetic completion", "Ok") { CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted })], 1, false);
    private sealed class Inventory(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventoryReader
    { public Task<InventorySnapshot> ReadAsync(CancellationToken token) => read(token); }
    private sealed class Resolver(CatalogResult catalog) : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) => Task.FromResult(catalog with
        {
            CheckedAt = DateTimeOffset.UtcNow,
            Relation = NumericReleaseVersion.Compare(catalog.Latest!.Version, app.InstalledVersion!),
            InstalledCopy = NativeScanFixture.Copy(app, catalog.Latest!)
        });
    }
    private sealed class Dependency : IDependencyReconciliation
    {
        public readonly TaskCompletionSource<DependencyReconciliationState> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public Task<DependencyReconciliationState> CheckAsync(CancellationToken token) { Calls++; return Ready.Task; }
    }
}
