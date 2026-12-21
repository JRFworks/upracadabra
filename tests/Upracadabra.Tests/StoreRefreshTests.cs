using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Xunit;

namespace Upracadabra.Tests;
public sealed class StoreRefreshTests
{
    private sealed class Store : IStoreUpdateProvider
    {
        public int Resets; public CancellationToken Session;
        public TaskCompletionSource<StoreAssessment>? Pending;
        public void Reset(CancellationToken token = default) { Resets++; Session = token; }
        public Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken token) => Pending?.Task.WaitAsync(token)
            ?? Task.FromResult(StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow() with { Installed = app }).Catalog.Store!);
    }
    private sealed class Resolver : IProgressCatalogResolver
    {
        public TaskCompletionSource<CatalogResult>? Pending; public bool FailedSource;
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Pending?.Task.WaitAsync(ct) ?? Task.FromResult(StorePrecedenceTests.NativeRow().Catalog);
        public Task<CatalogResult> ResolveAfterSourceFailureAsync(InstalledApp app, CancellationToken ct) { FailedSource = true; return ResolveAsync(app, ct); }
        public Task<CatalogResult> ResolveWithProgressAsync(InstalledApp app, bool source, IProgress<CatalogResult> progress, CancellationToken ct)
            => source ? ResolveAsync(app, ct) : ResolveAfterSourceFailureAsync(app, ct);
    }
    private sealed class Progress(Action<CatalogResult> callback) : IProgress<CatalogResult> { public void Report(CatalogResult value) => callback(value); }
    private sealed class Inventory : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([StorePrecedenceTests.NativeRow().Installed], [], DateTimeOffset.UtcNow)); }
    [Fact]
    public async Task DisablingStoreSkipsAllStoreWorkAndKeepsOtherSourcesAndCounts()
    {
        var store = new Store();
        var native = new Resolver { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var desktop = new Desktop();
        var coordinator = new RefreshCoordinator(new Inventory(), new StoreSupplementingResolver(native, store), desktopStore: desktop);
        coordinator.Preferences.Save(new(AtStartup: false, CheckStore: false));
        var pending = coordinator.RefreshAsync(default);
        Assert.True(SpinWait.SpinUntil(() => coordinator.Tally?.CurrentApp is not null, TimeSpan.FromSeconds(2)));
        Assert.Equal(new ScanTally(0,1,StorePrecedenceTests.NativeRow().Installed.Name), coordinator.Tally);
        native.Pending.SetResult(StorePrecedenceTests.NativeRow().Catalog);
        var row = Assert.Single((await pending).Rows);
        Assert.Null(row.Catalog.Store);
        Assert.Equal(new ScanTally(1,1), coordinator.Tally);
        Assert.Equal(0, store.Resets);
        Assert.Equal(0, desktop.Checks);
        coordinator.Preferences.Save(new());
        await coordinator.RefreshAsync(default);
        Assert.Equal(1, store.Resets);
        Assert.Equal(1, desktop.Checks);
    }

    [Fact]
    public void ShowsActiveWorkAcrossOverlappingChecksAndClearsOnCancellation()
    {
        var activity = new ScanActivity(3);
        var app = StorePrecedenceTests.NativeRow().Installed;
        using var stop = new CancellationTokenSource();
        using var first = activity.Start(app with { Name="Git" }, default);
        using var second = activity.Start(app with { Name="Bitwarden" }, default);
        using var third = activity.Start(app with { Name="Git" }, stop.Token);
        first.Dispose();
        Assert.Equal(new ScanTally(1,3,"Git"),activity.Read());
        stop.Cancel();
        third.Dispose();
        Assert.Equal(new ScanTally(1,3,"Bitwarden"),activity.Read());
        second.Dispose();
        Assert.Equal(new ScanTally(2,3),activity.Read());
    }
    private sealed class Desktop : IDesktopStoreChecks
    {
        public int Checks;
        public bool Enabled => true;
        public bool ReviewRequired => false;
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public void Disable() => throw new Exception();
        public Task<bool> PrepareAsync(Func<DesktopStoreTerms, Task<bool>> confirm, CancellationToken token) => throw new Exception();
        public Task<AppSnapshot> CheckAsync(AppSnapshot snapshot, CancellationToken token) { Checks++; return Task.FromResult(snapshot); }
    }

    [Fact]
    public async Task StoreCurrentIsRetainedWhileOtherSourceIsStillPending()
    {
        var native = new Resolver { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) }; var store = new Store();
        var first = new TaskCompletionSource<CatalogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new StoreSupplementingResolver(native, store);
        var work = resolver.ResolveWithProgressAsync(StorePrecedenceTests.NativeRow().Installed, true, new Progress(x => { if (x.Store is not null) first.TrySetResult(x); }), default);
        var partial = await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(StoreCheckOutcome.Current, partial.Store!.Outcome); Assert.False(work.IsCompleted);
        native.Pending.SetResult(StorePrecedenceTests.NativeRow().Catalog);
        var result = await work; Assert.Equal(StoreCheckOutcome.Current, result.Store!.Outcome); Assert.Equal("2.0.0.0", result.Latest!.Version);
    }
    [Fact]
    public async Task StoreRemainsIndependentWhenThePublicSourceFails()
    {
        var native = new Resolver(); var result = await new StoreSupplementingResolver(native, new Store()).ResolveAfterSourceFailureAsync(StorePrecedenceTests.NativeRow().Installed, default);
        Assert.True(native.FailedSource); Assert.Equal(StoreCheckOutcome.Current, result.Store!.Outcome);
    }
    [Fact]
    public async Task CoordinatorStartsANewStoreSessionForEachExplicitRefresh()
    {
        var store = new Store(); var coordinator = new RefreshCoordinator(new Inventory(), new StoreSupplementingResolver(new Resolver(), store));
        await coordinator.RefreshAsync(default); await coordinator.RefreshAsync(default);
        Assert.Equal(2, store.Resets); Assert.Equal(AppStatus.NoNewerCatalogVersion, Assert.Single(coordinator.CommittedSnapshot!.Rows).Status);
    }
    [Fact]
    public async Task CancelledResolverDoesNotPublishALateStoreAssessment()
    {
        var store = new Store { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) }; var count = 0;
        using var cancellation = new CancellationTokenSource();
        var work = new StoreSupplementingResolver(new Resolver(), store).ResolveWithProgressAsync(StorePrecedenceTests.NativeRow().Installed, true, new Progress(_ => count++), cancellation.Token);
        cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await work);
        var before = count; store.Pending.SetResult(StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow()).Catalog.Store!);
        await Task.Yield(); Assert.Equal(before, count);
    }
    [Fact]
    public async Task CachedStoreProofCannotRegainAuthorityAfterRowReevaluation()
    {
        var root = Path.Combine(Path.GetTempPath(), "upracadabra-store-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow()); var cache = new SnapshotCache(root);
            await cache.SaveAsync(new([row], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true), default);
            var loaded = Assert.Single((await cache.LoadAsync(default))!.Rows);
            Assert.True(loaded.Catalog.Store!.IsCached);
            var evaluated = AppStatusEvaluator.Evaluate(loaded.Installed, loaded.Catalog, DateTimeOffset.UtcNow);
            Assert.NotEqual(StoreCheckOutcome.Current, StorePreferencePolicy.GetOpinion(evaluated, DateTimeOffset.UtcNow));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
