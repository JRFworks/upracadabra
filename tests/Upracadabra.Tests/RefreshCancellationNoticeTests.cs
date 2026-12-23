using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class RefreshCancellationNoticeTests
{
    private sealed class Inventory(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => read(ct);
    }
    private sealed class Resolver(CatalogResult catalog) : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(catalog);
    }
    private sealed class Fixture : IDisposable
    {
        public readonly ManualClock Clock = new();
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly MainWindowViewModel Model;
        public Func<CancellationToken, Task<InventorySnapshot>> Read;
        public Fixture(bool withSnapshot = true)
        {
            var row = BatchElevationTests.Review().Row;
            Read = async ct =>
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new([], [], Clock.GetUtcNow());
            };
            Model = new(new(new Inventory(ct => Read(ct)), new Resolver(row.Catalog)), timeProvider: Clock) { UpdatesOnly = false };
            if (withSnapshot)
            {
                var now = Clock.GetUtcNow();
                Model.SetSnapshot(new([row], ["Fixture coverage warning"], now, now, true));
                Model.SearchText = row.Installed.Name;
                Model.SelectedKey = MainWindowViewModel.RowKey(row);
            }
        }
        public async Task CancelAsync()
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var refresh = Model.RefreshAsync();
            await Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Model.CancelRefresh();
            await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        }
        public void Dispose() => Model.StopDependencyChecks();
    }

    [Fact]
    public async Task RetainedCancellationNoticeExpiresAfterFiveSecondsWithoutChangingRetainedEvidence()
    {
        using var fixture = new Fixture();
        var vm = fixture.Model;
        var rows = vm.VisibleApps.ToArray();
        var timestamp = vm.LastCheckedAt;
        var selected = vm.SelectedKey;
        var search = vm.SearchText;
        await fixture.CancelAsync();
        Assert.True(vm.ShowRefreshCancelledNotice);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(4999));
        vm.ReevaluateFreshness();
        vm.SetSort(AppSortColumn.InstalledVersion, true);
        Assert.True(vm.ShowRefreshCancelledNotice);
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ShowRefreshCancelledNotice) && !vm.ShowRefreshCancelledNotice) dismissed.TrySetResult();
        };
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Task.WhenAny(dismissed.Task, Task.Delay(TimeSpan.FromSeconds(1)));
        Assert.False(vm.ShowRefreshCancelledNotice);
        Assert.True(dismissed.Task.IsCompletedSuccessfully);
        Assert.Equal("Refresh cancelled", vm.RefreshMessage);
        Assert.Equal(rows, vm.VisibleApps);
        Assert.Equal(timestamp, vm.LastCheckedAt);
        Assert.Equal(selected, vm.SelectedKey);
        Assert.Equal(search, vm.SearchText);
        Assert.False(vm.UpdatesOnly);
        Assert.Equal(new[] { "Fixture coverage warning" }, vm.CoverageWarnings);
        vm.ReevaluateFreshness();
        Assert.False(vm.ShowRefreshCancelledNotice);
    }

    [Fact]
    public async Task EarlierExpiryCannotDismissASecondCancellationNotice()
    {
        using var fixture = new Fixture();
        await fixture.CancelAsync();
        fixture.Clock.Advance(TimeSpan.FromSeconds(4));
        fixture.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = fixture.Model.RefreshAsync();
        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(fixture.Model.ShowRefreshCancelledNotice);
        fixture.Model.CancelRefresh();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fixture.Model.ShowRefreshCancelledNotice);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(30);
        Assert.True(fixture.Model.ShowRefreshCancelledNotice);
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(fixture.Model.ShowRefreshCancelledNotice) && !fixture.Model.ShowRefreshCancelledNotice) dismissed.TrySetResult();
        };
        fixture.Clock.Advance(TimeSpan.FromSeconds(4));
        await Task.WhenAny(dismissed.Task, Task.Delay(TimeSpan.FromSeconds(1)));
        Assert.False(fixture.Model.ShowRefreshCancelledNotice);
    }

    [Fact]
    public async Task EarlierNoticeExpiryLeavesNewerCoverageFeedbackAlone()
    {
        using var fixture = new Fixture();
        await fixture.CancelAsync();
        fixture.Read = _ => throw new InvalidOperationException("Synthetic inventory failure");
        await fixture.Model.RefreshAsync();
        var failure = fixture.Model.RefreshMessage;
        Assert.Equal("Refresh complete with coverage limits", failure);
        var warnings = fixture.Model.CoverageWarnings.ToArray();
        Assert.NotEmpty(warnings);
        Assert.False(fixture.Model.ShowRefreshCancelledNotice);
        fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(30);
        Assert.Equal(failure, fixture.Model.RefreshMessage);
        Assert.Equal(warnings, fixture.Model.CoverageWarnings);
        Assert.False(fixture.Model.ShowRefreshCancelledNotice);
    }

    [Fact]
    public async Task FirstScanRetryRemainsAvailableAfterNoticeDuration()
    {
        using var fixture = new Fixture(withSnapshot: false);
        await fixture.CancelAsync();
        Assert.False(fixture.Model.ShowRefreshCancelledNotice);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(30);
        Assert.Equal("Scan cancelled", fixture.Model.EmptyMessage);
        Assert.True(fixture.Model.CanRetryScan);
        Assert.Null(fixture.Model.LastCheckedAt);
    }
}
