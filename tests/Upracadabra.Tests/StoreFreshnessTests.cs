using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class StoreFreshnessTests
{
    private sealed class Inventory : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => throw new InvalidOperationException(); }
    private sealed class Resolver : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException(); }
    [Fact]
    public void FreshStoreCurrentSurvivesLocalAgeingWhenOtherSourceFailed()
    {
        var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow()); var clock = new ManualClock();
        row = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { Outcome = CheckOutcome.Failed }, clock.GetUtcNow());
        var vm = new MainWindowViewModel(new(new Inventory(), new Resolver()), timeProvider: clock) { UpdatesOnly = false };
        try
        {
            vm.SetSnapshot(new([row], [], clock.GetUtcNow(), clock.GetUtcNow(), true)); vm.ReevaluateFreshness();
            var current = Assert.Single(vm.VisibleApps); Assert.False(current.IsStale);
            Assert.Equal("No update available", RowPresentation.Status(current, clock.GetUtcNow())); Assert.Equal(0, vm.UpdateCount);
        }
        finally { vm.StopDependencyChecks(); }
    }
    [Fact]
    public void StoreExpiryRestoresTheRetainedNativeNewerReferenceAndFooter()
    {
        var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow()); var clock = new ManualClock();
        row = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog, clock.GetUtcNow());
        var vm = new MainWindowViewModel(new(new Inventory(), new Resolver()), timeProvider: clock) { UpdatesOnly = false };
        try
        {
            vm.SetSnapshot(new([row], [], clock.GetUtcNow(), clock.GetUtcNow(), true)); Assert.Equal(0, vm.UpdateCount);
            clock.Advance(TimeSpan.FromMinutes(31)); vm.ReevaluateFreshness();
            Assert.Equal(AppStatus.UpdateAvailable, Assert.Single(vm.VisibleApps).Status); Assert.Equal(1, vm.UpdateCount);
        }
        finally { vm.StopDependencyChecks(); }
    }
    [Fact]
    public void AgeingNeverReactivatesCachedStoreAuthority()
    {
        var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow()); var clock = new ManualClock();
        row = row with { IsStale = true, Catalog = row.Catalog with { Store = row.Catalog.Store! with { IsCached = true } } };
        var vm = new MainWindowViewModel(new(new Inventory(), new Resolver()), timeProvider: clock) { UpdatesOnly = false };
        try { vm.SetSnapshot(new([row], [], clock.GetUtcNow(), clock.GetUtcNow(), true)); vm.ReevaluateFreshness(); Assert.True(Assert.Single(vm.VisibleApps).IsStale); }
        finally { vm.StopDependencyChecks(); }
    }
}
