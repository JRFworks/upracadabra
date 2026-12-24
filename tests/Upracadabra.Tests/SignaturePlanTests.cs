using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class SignaturePlanTests
{
    private static AppRow Offer(string id, string? name = null) => NativeScanFixture.Available(new(
        new(id, name ?? id, "Publisher", "1.0", "x64", "user", "", ["Fixture"]) { ProductCode = id, InstallerType = "msi" },
        new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, id, "2.0", "", "x64", "msi", null) { Scope = "user", IsApplicable = true },
            VersionRelation.Greater, DateTimeOffset.UtcNow, "Fixture"), AppStatus.UpdateAvailable, false));

    private sealed class Empty : IInventoryReader, ICatalogResolver
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => throw new InvalidOperationException();
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException();
    }

    private static AppSnapshot Scan(params AppRow[] rows) => new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true);
    private static MainWindowViewModel Model(params AppRow[] rows)
    {
        var vm = new MainWindowViewModel(new(new Empty(), new Empty()));
        vm.SetSnapshot(Scan(rows));
        return vm;
    }

    [Fact] public void SelectionIsPerInstallationAndIndependentOfHighlightedRow()
    {
        var vm = Model(Offer("One","Reader"), Offer("Two","Reader"), Offer("Three"), Offer("Four") with { IsStale=true });
        var plan = vm.Plan;
        Assert.Equal(3, plan.Selected.Count);
        var first = plan.Selected.First(r => r.Installed.Identity == "One");
        var second = plan.Selected.First(r => r.Installed.Identity == "Two");
        vm.SelectedKey = MainWindowViewModel.RowKey(first);
        vm.IncludeInPlan(second, false);
        Assert.Same(first, vm.SelectedRow);
        Assert.Equal(2, vm.Plan.Selected.Count);
        Assert.Contains(first, vm.Plan.Selected);
        Assert.DoesNotContain(second, vm.Plan.Selected);
        Assert.Equal(3, vm.AutomaticUpdateCount);
        Assert.Empty(vm.ResolvePlan(plan));
        Assert.Equal(2, vm.ResolvePlan(vm.Plan).Count);
    }

    [Fact] public void OnlyVisibleCheckedAppsCanReachReviewAndSearchPreservesChoices()
    {
        var vm = Model(Offer("First"), Offer("Second"), Offer("Third"));
        vm.SearchText = "Second";
        Assert.Equal("Second", Assert.Single(vm.ResolvePlan(vm.Plan)).Installed.Identity);
        vm.IncludeInPlan(null, false);
        Assert.Empty(vm.Plan.Selected);
        vm.SearchText = "";
        Assert.Equal(["First", "Third"], vm.Plan.Selected.Select(x => x.Installed.Identity));
        vm.SourceFilter = UpdateSource.Store;
        Assert.Empty(vm.Plan.Selected);
        Assert.Empty(vm.VisibleApps);
        vm.SourceFilter = UpdateSource.WinGet;
        Assert.Equal(2, vm.Plan.Selected.Count);
        vm.UpdatesOnly = false;
        Assert.Empty(vm.Plan.Selected);
        vm.UpdatesOnly = true;
        Assert.Equal(2, vm.Plan.Selected.Count);
        vm.IncludeInPlan(null, true);
        Assert.Equal(3, vm.Plan.Selected.Count);
    }

    [Fact] public void ChangedOrBusyPlanCannotBeSubmitted()
    {
        var vm = Model(Offer("One"), Offer("Two"));
        var plan = vm.Plan;
        using (vm.TryBeginUpdateCommand())
        {
            vm.IncludeInPlan(null, false);
            Assert.Equal(2, vm.Plan.Selected.Count);
            Assert.Empty(vm.ResolvePlan(plan));
        }
        vm.SetSnapshot(Scan(Offer("One"), Offer("Two") with { IsStale = true }));
        Assert.Empty(vm.ResolvePlan(plan));
        Assert.Single(vm.ResolvePlan(vm.Plan));
        vm.IncludeInPlan(plan.Selected[0], false);
        Assert.Single(vm.Plan.Selected);
    }

    [Fact] public void TwoRegistrationsWithOneKeyCanNeverEnterThePlanEvenWhenOnlyOneMatches()
    {
        var first = Offer("Conflicting", "First copy");
        var second = Offer("Conflicting", "Second copy");
        var vm = Model(first, second, Offer("Distinct"));
        Assert.Equal(MainWindowViewModel.RowKey(first), MainWindowViewModel.RowKey(second));
        Assert.Equal("Distinct", Assert.Single(vm.Plan.Eligible).Installed.Name);
        vm.SearchText = "First copy";
        Assert.Single(vm.VisibleApps);
        Assert.Empty(vm.Plan.Eligible);
        Assert.Empty(vm.ResolvePlan(vm.Plan));
    }

    [Fact] public void SourceFilterHonorsStorePrecedenceAndClearsTheBatch()
    {
        var store = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow(), 3);
        var vm = Model(Offer("Desktop"), store);
        Assert.Equal(2, vm.GridRows.Count);
        Assert.Equal("Desktop", Assert.Single(vm.Plan.Selected).Installed.Name);
        Assert.Same(vm.GridRows[1], vm.Plan.FirstSeparate);
        Assert.True(vm.Plan.HasGroups);
        vm.IncludeInPlan(null, false);
        Assert.True(vm.Plan.HasGroups); // Unchecking keeps each section intact.
        vm.IncludeInPlan(null, true);
        vm.SourceFilter = UpdateSource.Store;
        Assert.Equal(store.Installed.Identity, Assert.Single(vm.GridRows).Installed.Identity);
        Assert.Empty(vm.Plan.Selected);
        Assert.False(vm.Plan.HasGroups);
        Assert.Equal(1, vm.Plan.SeparateCount);
        vm.SourceFilter = UpdateSource.WinGet;
        Assert.Equal("Desktop", Assert.Single(vm.GridRows).Installed.Name);
        Assert.Single(vm.Plan.Selected);
        Assert.Null(vm.Plan.FirstSeparate);
        Assert.False(vm.Plan.HasGroups);
        vm.SourceFilter = UpdateSource.All;
        Assert.True(vm.Plan.HasGroups);
        vm.SearchText = "Store fixture";
        Assert.False(vm.Plan.HasGroups);
        vm.SearchText = "no match";
        Assert.Empty(vm.GridRows);
        Assert.False(vm.Plan.HasGroups);
        vm.SearchText = "";
        Assert.True(vm.Plan.HasGroups);
    }

    [Fact] public void ALongListKeepsItsSelectionsThroughSortAndNewScan()
    {
        var rows = Enumerable.Range(1, 40).Select(i => Offer($"Item{i:D2}")).ToArray();
        var vm = Model(rows);
        var first = vm.Plan.Selected[0];
        vm.IncludeInPlan(first, false);
        vm.SetSort(AppSortColumn.Name, true);
        Assert.Equal(39, vm.Plan.Selected.Count);
        Assert.DoesNotContain(first, vm.Plan.Selected);
        vm.SetSnapshot(Scan(rows.Select(x => x with { }).ToArray()));
        Assert.Equal(39, vm.Plan.Selected.Count);
        Assert.DoesNotContain(vm.Plan.Selected, r => r.Installed.Identity == first.Installed.Identity);
    }
}
