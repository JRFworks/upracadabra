using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class FinalRefreshFeedbackTests
{
    private const string RefreshRequired = "This installation needs a fresh update check. Refresh to check again.";
    private const string Expired = "This update information has expired. Refresh to check again.";

    private sealed class Inventory(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => read(ct);
    }
    private sealed class Resolver(CatalogResult catalog) : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(catalog);
    }
    private sealed class Dependency(AppRow row) : IDependencyReconciliation
    {
        private bool activated;
        public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct)
        {
            if (activated) return Task.FromResult(new DependencyReconciliationState(false, "Ready", []));
            activated = true;
            return Task.FromResult(new DependencyReconciliationState(false, "Activated",
                [new(Guid.NewGuid(), UpdatePlanningRequest.Fingerprint(row.Installed), "1.29.380", "1.29.380.0")]));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledHeldCompletionOrActivationRetainsProtectionAndHonestFeedback(bool activation)
    {
        var row = activation ? NativeScanFixture.Available(DependencyUpdateFlowTests.Review().Row, mappedVersion: "1.29.379")
            : BatchElevationTests.Review().Row;
        var now = DateTimeOffset.UtcNow;
        Assert.True(AppUpdateEligibility.CanReview(row, now));
        var old = new AppSnapshot([row], [], now, now, true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var inventory = new Inventory(async _ =>
        {
            Interlocked.Increment(ref calls); entered.TrySetResult();
            await released.Task; returned.TrySetResult();
            return new([], [], DateTimeOffset.UtcNow);
        });
        var coordinator = new RefreshCoordinator(inventory, new Resolver(row.Catalog));
        coordinator.RestoreSnapshot(old);
        var root = Path.Combine(Path.GetTempPath(), "upracadabra-final-feedback-" + Guid.NewGuid().ToString("N"));
        var cache = new SnapshotCache(root);
        await cache.SaveAsync(old, default);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(root, "snapshot.json"));
        var vm = new MainWindowViewModel(coordinator, cache, dependency: activation ? new Dependency(row) : null) { UpdatesOnly = false };
        vm.SetSnapshot(old);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.RefreshOperationActive) && !vm.RefreshOperationActive) closed.TrySetResult();
        };
        try
        {
            Task run;
            if (activation)
            {
                await vm.CheckDependencyAsync();
                run = vm.ActivationRefreshTask;
            }
            else
            {
                var result = new AppUpdateResult(true, "Synthetic complete", "Ok") { CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted };
                run = vm.RefreshAfterCompletedUpdatesAsync(new([new(row, BatchItemDisposition.Updated, result.Message, result)], 1, false));
            }
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            vm.CancelRefresh();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var retained = Assert.Single(vm.VisibleApps);
            Assert.True(retained.IsStale);
            Assert.Equal(AppStatus.NotChecked, retained.Status);
            Assert.Equal(row.Catalog.CheckedAt, retained.Catalog.CheckedAt);
            Assert.False(AppStatusEvaluator.IsStale(retained.Catalog, DateTimeOffset.UtcNow));
            Assert.False(vm.CanApplyUpdate(row));
            Assert.Empty(vm.AutomaticUpdateQueue);
            Assert.Equal(!activation, vm.IsCompletionPending(row));
            Assert.Equal("Refresh cancelled", vm.RefreshMessage);
            AssertReason(retained, RefreshRequired);

            released.TrySetResult();
            await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, calls);
            Assert.Same(old, coordinator.CommittedSnapshot);
            Assert.Equal(now, vm.LastCheckedAt);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(root, "snapshot.json")));
            Assert.Equal("Refresh cancelled", vm.RefreshMessage);
            Assert.False(vm.RefreshOperationActive);
            Assert.False(vm.CanApplyUpdate(row));
            AssertReason(Assert.Single(vm.VisibleApps), RefreshRequired);
        }
        finally { released.TrySetResult(); vm.StopDependencyChecks(); }
    }

    [Theory]
    [InlineData("checked", Expired)]
    [InlineData("source", Expired)]
    [InlineData("assessment", Expired)]
    [InlineData("invalidated", RefreshRequired)]
    [InlineData("future", RefreshRequired)]
    [InlineData("failed", "The installed update check failed. Refresh to try again.")]
    public void OnlyDemonstratedAgeExpiryGetsExpiryWording(string kind, string expected)
    {
        var row = BatchElevationTests.Review().Row;
        var old = DateTimeOffset.UtcNow.AddHours(-25);
        row = kind switch
        {
            "checked" => row with { IsStale = true, Catalog = row.Catalog with { CheckedAt = old } },
            "source" => row with { Catalog = row.Catalog with { Latest = row.Catalog.Latest! with { SourceUpdatedAt = old } } },
            "assessment" => row with { Catalog = row.Catalog with { InstalledCopy = row.Catalog.InstalledCopy! with { UpdateAssessment = row.Catalog.InstalledCopy.UpdateAssessment! with { ObservedAt = old } } } },
            "invalidated" => row with { IsStale = true },
            "future" => row with { Catalog = row.Catalog with { CheckedAt = DateTimeOffset.UtcNow.AddHours(1) } },
            _ => row with { Catalog = row.Catalog with { Outcome = CheckOutcome.Failed } }
        };
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        AssertReason(row, expected);
    }

    private static void AssertReason(AppRow row, string expected)
    {
        var details = RowDetailsFormatter.Format(row);
        var tip = RowPresentation.VersionTip(row);
        Assert.StartsWith(expected + "\n", details);
        Assert.StartsWith(expected + "\n", tip);
        foreach (var text in new[] { details, tip })
        {
            Assert.DoesNotContain("migration", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("manual installation is safe", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("must install manually", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("preserves data", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
