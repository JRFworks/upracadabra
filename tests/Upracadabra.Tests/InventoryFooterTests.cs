using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InventoryFooterTests
{
    private sealed class Inventory(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => read(ct);
    }
    private sealed class Resolver : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException("No lookup needed");
    }
    private static MainWindowViewModel Model(params AppRow[] rows)
    {
        var vm = new MainWindowViewModel(new(new Inventory(_ => Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow))), new Resolver()));
        var now = DateTimeOffset.UtcNow;
        vm.SetSnapshot(new(rows, [], now, now, true));
        return vm;
    }
    private static AppRow ManualRow()
    {
        var row = BatchElevationTests.Review("Fixture.Manual").Row;
        var binding = new ProviderBinding("winget", row.Catalog.Latest!.SourceId, row.Catalog.Latest.PackageId,
            row.Installed.Channel, row.Installed.Identity, row.Installed.Scope, row.Installed.Architecture, row.Installed.ProductCode, null) { InstalledVersion = row.Installed.InstalledVersion };
        var now = DateTimeOffset.UtcNow;
        var page = new Uri("https://example.test/download");
        var observation = new ReleaseObservation(binding, "2.0", VersionRelation.Greater, ObservationState.Fresh, now, null,
            new("https://example.test/releases.json"), page, "Synthetic verified release page");
        return row with { Catalog = row.Catalog with { InstalledCopy = null, NativeBinding = binding, Observations = [observation], DisplayLatest = observation,
            OfficialPageActions = [new(binding, page, now, observation.Evidence)] } };
    }

    [Theory]
    [InlineData(0, "0 updates available • 0 applications • ")]
    [InlineData(1, "1 update available • 1 application • ")]
    [InlineData(2, "2 updates available • 2 applications • ")]
    public void FooterUsesHonestZeroSingularAndPlural(int count, string prefix)
    {
        var rows = Enumerable.Range(0, count).Select(i => BatchElevationTests.Review("Fixture." + i).Row).ToArray();
        var vm = Model(rows);
        try { Assert.StartsWith(prefix, vm.InventorySummary); }
        finally { vm.StopDependencyChecks(); }
    }

    [Fact]
    public void AllAppsKeepsUnresolvedRowsSearchableWithoutChangingUpdateScope()
    {
        var ready = BatchElevationTests.Review().Row;
        var failed = BatchElevationTests.Review("Fixture.Unmatched").Row with { Status = AppStatus.Unmatched };
        var stale = BatchElevationTests.Review("Fixture.Stale").Row with { Status = AppStatus.NotChecked, IsStale = true };
        var vm = Model(ready, failed, stale);
        try
        {
            vm.AllApps = true;
            Assert.False(vm.UpdatesOnly);
            Assert.True(vm.AllApps);
            Assert.Equal(2, vm.UnresolvedCount);
            Assert.Equal(3, vm.VisibleApps.Count);
            Assert.Single(vm.AutomaticUpdateQueue);
            vm.SearchText = "Fixture.Unmatched";
            Assert.Equal(failed.Installed, Assert.Single(vm.VisibleApps).Installed);
            vm.SearchText = "";
            vm.AllApps = true;
            Assert.Equal(3, vm.VisibleApps.Count);
            vm.UpdatesOnly = true;
            Assert.Single(vm.VisibleApps);
        }
        finally { vm.StopDependencyChecks(); }
    }

    [Fact]
    public void FooterCountsManualAndAutomaticRowsAcrossTheInventoryRegardlessOfFilters()
    {
        var automatic = BatchElevationTests.Review().Row;
        var manual = ManualRow();
        var unknown = BatchElevationTests.Review("Fixture.Unknown").Row;
        unknown = unknown with { Status = AppStatus.CheckFailed, Catalog = unknown.Catalog with { Outcome = CheckOutcome.Failed } };
        var vm = Model(automatic, manual, unknown);
        try
        {
            Assert.True(vm.CanApplyUpdate(automatic));
            Assert.False(vm.CanApplyUpdate(manual));
            Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(manual), out _));
            Assert.Equal("Release page", RowPresentation.PageActionLabel(manual));
            Assert.Equal(2, vm.UpdateCount);
            Assert.Equal(1, vm.AutomaticUpdateCount);
            Assert.StartsWith("2 newer releases • 3 applications • ", vm.InventorySummary);
            var summary = vm.InventorySummary;
            vm.SearchText = "Fixture.Manual";
            Assert.Single(vm.VisibleApps);
            Assert.Equal(summary, vm.InventorySummary);
            vm.UpdatesOnly = false;
            vm.SearchText = "does not exist";
            Assert.Empty(vm.VisibleApps);
            Assert.Equal(summary, vm.InventorySummary);
        }
        finally { vm.StopDependencyChecks(); }
    }

    [Fact]
    public async Task RefreshCancellationKeepsInventoryCountsAndOriginalTimestamp()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inventory = new Inventory(async ct => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return new([], [], DateTimeOffset.UtcNow); });
        var vm = new MainWindowViewModel(new(inventory, new Resolver()));
        var now = DateTimeOffset.UtcNow;
        vm.SetSnapshot(new([BatchElevationTests.Review().Row, ManualRow()], [], now, now, true));
        var summary = vm.InventorySummary;
        try
        {
            Assert.StartsWith("2 newer releases • 2 applications • ", summary);
            var run = vm.RefreshAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(summary, vm.InventorySummary);
            vm.CancelRefresh();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(vm.ShowRefreshCancelledNotice);
            Assert.Equal(summary, vm.InventorySummary);
            Assert.Equal(now, vm.LastCheckedAt);
        }
        finally { vm.StopDependencyChecks(); }
    }

    [Fact]
    public void DetailsActionCannotSwitchDestinationOrSurviveRefreshOrAChangeOfInstallation()
    {
        var vm = Model(ManualRow());
        var current = Assert.Single(vm.VisibleApps);
        var now = DateTimeOffset.UtcNow;
        var action = AppDetailsAction.For(current, now);
        Assert.Equal(DetailRoute.Page, action.Route);
        Assert.Equal(new Uri("https://example.test/download"), action.Page);
        Assert.True(vm.CanUseDetailsAction(current, action));
        Assert.False(vm.CanUseDetailsAction(current, action with { Page = new("https://example.test/unrelated") }));
        Assert.False(vm.CanUseDetailsAction(current with { Installed = current.Installed with { InstalledVersion = "7" } }, action));
        using (vm.TryBeginUpdateCommand()) Assert.False(vm.CanUseDetailsAction(current, action));
        var stale = current with { IsStale = true };
        vm.SetSnapshot(new([stale], [], now, now, true));
        Assert.False(vm.CanUseDetailsAction(current, action));
        Assert.Equal(DetailRoute.Scan, AppDetailsAction.For(stale, now).Route);
        Assert.Null(AppDetailsAction.For(stale, now).Page);
        Assert.Equal(DetailRoute.None, AppDetailsAction.For(current with { FollowUp = PreviousUpdate.Restart }, now).Route);
        Assert.DoesNotContain("refresh", RowDetailsFormatter.Facts(stale, now), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScanBreakdownAccountsForEveryUnresolvedAppOnceRegardlessOfView()
    {
        var list = new[] { AppStatus.CheckFailed, AppStatus.Unmatched, AppStatus.Unmatched, AppStatus.UnknownVersion,
            AppStatus.Ambiguous, AppStatus.NotChecked };
        var rows = list.Select((status, i) => BatchElevationTests.Review("Fixture.Tool" + i).Row with
            { Status = status, IsStale = status is AppStatus.CheckFailed or AppStatus.NotChecked }).ToArray();
        var vm = Model([.. rows, ManualRow()]);
        vm.SearchText = "not in the list";
        Assert.Empty(vm.VisibleApps);
        Assert.Equal(1, vm.UpdateCount);
        Assert.Equal(6, vm.UnresolvedCount);
        Assert.Equal(6, vm.UnresolvedReasons.Values.Sum());
        Assert.Equal(2, vm.UnresolvedReasons["No matching source"]);
        Assert.Equal(2, vm.UnresolvedReasons["Unclear version or edition"]);
        Assert.Equal(1, vm.UnresolvedReasons["Check failed"]);
        Assert.Equal(1, vm.UnresolvedReasons["Needs a new check"]);
    }

    [Fact]
    public void BeforeFirstScanFooterDoesNotInventATimestamp()
    {
        var vm = new MainWindowViewModel(new(new Inventory(_ => Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow))), new Resolver()));
        try { Assert.Contains("Check now", vm.InventorySummary); Assert.DoesNotContain("0 updates", vm.InventorySummary); }
        finally { vm.StopDependencyChecks(); }
    }
}
