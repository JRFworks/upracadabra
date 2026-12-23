using Upracadabra.App;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public class MainWindowViewModelTests
{
    private static AppRow Row(string id, string name, AppStatus status, string version) => new(new(id, name, "Publisher", version, "x64", "user", "", ["fixture"]),
        new(MatchConfidence.High, CheckOutcome.Success, new("source", id, version, "", "x64", "exe", null), VersionRelation.Equal, DateTimeOffset.UtcNow, "fixture"), status, false);
    private static MainWindowViewModel ViewModel => new(new RefreshCoordinator(new EmptyInventory(), new NoResolver())) { UpdatesOnly = false };
    private static AppSnapshot Snapshot => new([Row("alpha", "Alpha", AppStatus.UpdateAvailable, "1.10"), Row("beta", "Beta", AppStatus.Unmatched, "1.9")], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true);

    [Fact] public void SelectionReusesTheVisibleProjectionUntilItsInputsChange()
    {
        var vm=ViewModel;vm.SetSnapshot(Snapshot);var first=vm.VisibleApps;
        Assert.Same(first,vm.VisibleApps);vm.SelectedKey=MainWindowViewModel.RowKey(first[0]);Assert.Same(first,vm.VisibleApps);
        vm.SearchText="alpha";var filtered=vm.VisibleApps;Assert.NotSame(first,filtered);Assert.Single(filtered);Assert.Same(filtered,vm.VisibleApps);
        vm.SetSort(AppSortColumn.InstalledVersion,true);Assert.NotSame(filtered,vm.VisibleApps);
    }
    [Fact] public void SelectionOfALargeInventoryDoesNoProviderWorkAndKeepsOneProjection()
    {
        var vm=ViewModel;var rows=Enumerable.Range(0,1200).Select(i=>Row("fixture"+i,"App "+i,AppStatus.UpdateAvailable,"1.0")).ToArray();
        vm.SetSnapshot(new(rows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var projection=vm.VisibleApps;var watch=System.Diagnostics.Stopwatch.StartNew();
        for(var i=0;i<100;i++){vm.SelectedKey=MainWindowViewModel.RowKey(projection[i]);Assert.True(vm.HasVisibleSelection);Assert.Same(projection,vm.VisibleApps);}
        Assert.True(watch.Elapsed<TimeSpan.FromSeconds(1),"One hundred local selection changes should not sort/rebuild 1200 rows each time.");
    }
    [Fact] public void LocalSearchAndUpdateTogglePreserveSelectionAndUncertainty()
    {
        var vm = ViewModel; vm.SetSnapshot(Snapshot); vm.SelectedKey = MainWindowViewModel.RowKey(Snapshot.Rows[0]);
        vm.SearchText = "Publisher"; Assert.Equal(2, vm.VisibleApps.Count);
        vm.UpdatesOnly = true; Assert.Single(vm.VisibleApps); Assert.Equal(1, vm.UnresolvedCount); Assert.NotNull(vm.SelectedKey);
        vm.SearchText = "beta"; Assert.Empty(vm.VisibleApps); Assert.NotNull(vm.SelectedKey);
    }
    [Fact] public void SortInstalledVersionsNumericallyForDisplay()
    { var vm = ViewModel; vm.SetSnapshot(Snapshot); vm.SetSort(AppSortColumn.InstalledVersion, false); Assert.Equal("beta", vm.VisibleApps[0].Installed.Identity); }
    [Fact] public void SearchIncludesPackageIdentifier()
    { var vm = ViewModel; vm.SetSnapshot(Snapshot); vm.SearchText = "alpha"; Assert.Equal("Alpha", Assert.Single(vm.VisibleApps).Installed.Name); }
    [Fact] public void VanishedSelectionClearsInsteadOfBorrowingAnotherIdentity()
    { var vm = ViewModel; vm.SetSnapshot(Snapshot); vm.SelectedKey = MainWindowViewModel.RowKey(Snapshot.Rows[0]); vm.SetSnapshot(Snapshot with { Rows = [Snapshot.Rows[1]] }); Assert.Null(vm.SelectedKey); }
    [Fact] public void StaleNoNewerObservationCountsAsUnresolved()
    {
        var vm = ViewModel; vm.SetSnapshot(Snapshot with { Rows = [Snapshot.Rows[0] with { Status = AppStatus.NoNewerCatalogVersion, IsStale = true }] });
        Assert.Equal(1, vm.UnresolvedCount);
    }
    [Fact] public async Task RefreshDisablesPrecedingInstallerLinkWhileInventoryIsPending()
    {
        var inventory = new PendingInventory(); var vm = new MainWindowViewModel(new RefreshCoordinator(inventory, new NoResolver()));
        var row = Snapshot.Rows[0] with { Catalog = Snapshot.Rows[0].Catalog with { Link = new(DownloadKind.Installer, new("https://example.invalid/installer.exe"), "fixture") } };
        vm.SetSnapshot(Snapshot with { Rows = [row] });
        var refresh = vm.RefreshAsync();
        Assert.Equal(DownloadKind.Unavailable, Assert.Single(vm.VisibleApps).Catalog.Link.Kind);
        Assert.False(vm.VisibleApps[0].IsStale); Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out _)); vm.CancelRefresh(); await refresh;
        Assert.Equal("alpha", Assert.Single(vm.VisibleApps).Installed.Identity);
    }
    private sealed class StartupFixture : IInventoryReader, ICatalogResolver
    {
        public bool Empty, Unavailable, Newer;
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InventorySnapshot(Empty ? [] : [Snapshot.Rows[0].Installed], [], DateTimeOffset.UtcNow));
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(Unavailable
            ? new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture")
            : Snapshot.Rows[0].Catalog with { Relation = Newer ? VersionRelation.Greater : VersionRelation.Equal });
    }

    [Fact]
    public async Task StartupLandingRequiresANewUnfilteredScanWithNoUpdates()
    {
        var source = new StartupFixture();
        var vm = new MainWindowViewModel(new RefreshCoordinator(source, source));
        Assert.False(vm.OpenStartupInventory());
        await vm.InitializeAsync();
        Assert.True(vm.OpenStartupInventory());
        Assert.True(vm.AllApps);
        Assert.Equal(0, vm.UnresolvedCount);
        Assert.False(vm.OpenStartupInventory());
        vm.UpdatesOnly = true;
        await vm.RefreshAsync();
        Assert.True(vm.UpdatesOnly);
        vm.SearchText = "Nothing";
        Assert.False(vm.OpenStartupInventory());
        vm.SearchText = "";
        vm.SourceFilter = UpdateSource.Store;
        Assert.False(vm.OpenStartupInventory());
        vm.SourceFilter = UpdateSource.All;
        source.Newer = true;
        await vm.RefreshAsync();
        Assert.Single(vm.DetectedUpdates);
        Assert.False(vm.OpenStartupInventory());
        source.Newer = false;
        source.Unavailable = true;
        await vm.RefreshAsync();
        Assert.True(vm.OpenStartupInventory());
        Assert.Equal(vm.TotalCount, vm.UnresolvedCount);
        vm.UpdatesOnly = true;
        source.Empty = true;
        await vm.RefreshAsync();
        Assert.False(vm.OpenStartupInventory());
    }

    private sealed class PendingInventory : IInventoryReader
    { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => new TaskCompletionSource<InventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously).Task; }
    private sealed class EmptyInventory : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow)); }
    private sealed class NoResolver : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException("Local filters must not call a catalog."); }

    [Fact] public async Task SingleAndBatchCommandsShareOneLeaseThroughRefreshAndRecoverAfterFailure()
    {
        var vm=ViewModel;vm.SetSnapshot(Snapshot);
        var notifications=new List<string?>();vm.PropertyChanged+=(_,e)=>notifications.Add(e.PropertyName);
        using(var command=vm.TryBeginUpdateCommand())
        {
            Assert.NotNull(command);Assert.False(vm.AreUpdateActionsEnabled);Assert.False(vm.CanStartBatch);
            Assert.Null(vm.TryBeginUpdateCommand());
            vm.SetAppUpdateBusy(true);Assert.Null(vm.TryBeginUpdateCommand());
            vm.SetAppUpdateBusy(false);
            await vm.RefreshAsync();
            Assert.False(vm.AreUpdateActionsEnabled);Assert.Null(vm.TryBeginUpdateCommand());
        }
        Assert.True(vm.AreUpdateActionsEnabled);
        Assert.Throws<InvalidOperationException>((Action)(()=>
        {
            using var failed=vm.TryBeginUpdateCommand();Assert.NotNull(failed);
            vm.SetAppUpdateBusy(true);
            try{throw new InvalidOperationException("Controlled preparation failure");}
            finally{vm.SetAppUpdateBusy(false);}
        }));
        Assert.True(vm.AreUpdateActionsEnabled);
        using var next=vm.TryBeginUpdateCommand();Assert.NotNull(next);
        Assert.Contains(nameof(vm.AreUpdateActionsEnabled),notifications);
    }
}
