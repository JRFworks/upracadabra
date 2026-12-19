using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class FinalReviewRegressionTests
{
    private static InstalledApp App(string id) => new(id, id, "Publisher", "1.0", "x64", "user", "", ["fixture"]);
    private static CatalogResult Result(DateTimeOffset now) => new(MatchConfidence.High, CheckOutcome.Success,
        new(ManifestResolver.PublicSourceId, "Example.App", "2.0", "", "x64", "exe", null), VersionRelation.Greater, now, "exact fixture")
        { Link = new(DownloadKind.OfficialPage, new("https://example.invalid/downloads/"), "official page") };

    [Fact] public async Task StalledSourceRetainsBothCompletedFallbacksAndDiscardsLateResults()
    {
        var clock = new ManualClock(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<InventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var completedCount = 0;
        var reader = new InventoryReader([new Source(_ => { started.SetResult(); return late.Task; }),
            new Source(_ => { if (Interlocked.Increment(ref completedCount) == 2) completed.SetResult(); return Task.FromResult(new InventorySnapshot([App("registry")], [], clock.GetUtcNow())); }),
            new Source(_ => { if (Interlocked.Increment(ref completedCount) == 2) completed.SetResult(); return Task.FromResult(new InventorySnapshot([App("current-user")], [], clock.GetUtcNow())); })], timeProvider: clock);
        var coordinator = new RefreshCoordinator(reader, new Resolver((_, _) => Task.FromResult(Result(clock.GetUtcNow()))), timeProvider: clock);
        var run = coordinator.RefreshAsync(CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); await completed.Task.WaitAsync(TimeSpan.FromSeconds(3)); await Task.Delay(50);
            clock.Advance(TimeSpan.FromSeconds(31)); var snapshot = await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(new[] { "current-user", "registry" }, snapshot.Rows.Select(x => x.Installed.Identity).Order());
            Assert.False(snapshot.Complete); Assert.Contains(snapshot.CoverageWarnings, x => x.Contains("budget"));
            late.SetResult(new([App("late")], [], clock.GetUtcNow())); await Task.Delay(30);
            Assert.Same(snapshot, coordinator.CommittedSnapshot); Assert.DoesNotContain(snapshot.Rows, x => x.Installed.Identity == "late");
        }
        finally { late.TrySetResult(new([], [], clock.GetUtcNow())); }
    }

    [Fact] public async Task StalledInventoryAndCatalogShareFourActualWorkSlotsAcrossRefreshes()
    {
        var clock = new ManualClock(); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fourStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int active = 0, maximum = 0;
        void Enter() { var count = Interlocked.Increment(ref active); lock (fourStarted) maximum = Math.Max(maximum, count); if (count == 4) fourStarted.TrySetResult(); }
        var sourceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new InventoryReader([new Source(async _ => { Enter(); sourceStarted.TrySetResult(); await release.Task; Interlocked.Decrement(ref active); return new([], [], clock.GetUtcNow()); }),
            new Source(_ => { fallbackDone.TrySetResult(); return Task.FromResult(new InventorySnapshot(Enumerable.Range(0, 8).Select(x => App(x.ToString())).ToList(), [], clock.GetUtcNow())); })], timeProvider: clock);
        var coordinator = new RefreshCoordinator(reader, new Resolver(async (_, _) => { Enter(); await release.Task; Interlocked.Decrement(ref active); return Result(clock.GetUtcNow()); }), timeProvider: clock);
        using var cancel = new CancellationTokenSource(); var first = coordinator.RefreshAsync(cancel.Token); Task<AppSnapshot>? next = null;
        try
        {
            await sourceStarted.Task.WaitAsync(TimeSpan.FromSeconds(3)); await fallbackDone.Task.WaitAsync(TimeSpan.FromSeconds(3)); await Task.Delay(50); clock.Advance(TimeSpan.FromSeconds(31));
            await fourStarted.Task.WaitAsync(TimeSpan.FromSeconds(3)); next = coordinator.RefreshAsync(cancel.Token); await Task.Delay(100);
            Assert.Equal(4, maximum);
        }
        finally
        {
            cancel.Cancel(); release.TrySetResult(); foreach (var task in new[] { first, next }.OfType<Task<AppSnapshot>>()) try { await task; } catch (OperationCanceledException) { }
        }
    }

    [Fact] public void AnOpenSnapshotAgesLocallyAndCannotOpenItsPreviouslyFreshLink()
    {
        var clock = new ManualClock(); var vm = new MainWindowViewModel(new RefreshCoordinator(new SourceReader(), new Resolver((_, _) => throw new InvalidOperationException("No network allowed."))), timeProvider: clock);
        var now = clock.GetUtcNow(); var row = AppStatusEvaluator.Evaluate(App("a"), Result(now), now); vm.SetSnapshot(new([row], [], now, now, true));
        Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _)); clock.Advance(TimeSpan.FromHours(25));
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _)); Assert.True(Assert.Single(vm.VisibleApps).IsStale); Assert.Equal(1, vm.UnresolvedCount);
    }

    [Fact] public void DetailsExposeLongLatestVersionConflictEvidenceAndDownloadTuple()
    {
        var now = DateTimeOffset.UtcNow; var latest = "2.123456789012345678901234567890-custom";
        var row = new AppRow(App("a") with { InstalledVersion = null, Architecture = null, ConflictingVersions = true, ObservedVersions = ["v1-old", "v1-new"] },
            Result(now) with { Latest = Result(now).Latest! with { Version = latest }, Evidence = "Architecture inferred from exact installed-version product code." }, AppStatus.UnknownVersion, false);
        var text = RowDetailsFormatter.Format(row);
        Assert.Contains(latest, text); Assert.Contains("v1-old, v1-new", text); Assert.Contains("x64", text); Assert.Contains("exe", text); Assert.Contains("inferred", text);
    }

    [Fact] public void EmptyInventorySearchAndUpdatesHaveDistinctMessages()
    {
        var vm = new MainWindowViewModel(new RefreshCoordinator(new SourceReader(), new Resolver((_, _) => throw new InvalidOperationException())));
        var now = DateTimeOffset.UtcNow; vm.SetSnapshot(new([], [], now, now, true)); var empty = vm.EmptyMessage;
        var row = AppStatusEvaluator.Evaluate(App("a"), Result(now) with { Relation = VersionRelation.Equal }, now); vm.SetSnapshot(new([row], [], now, now, true));
        vm.SearchText = "no-match"; var search = vm.EmptyMessage; Assert.True(vm.CanClearSearch); vm.SearchText = ""; vm.UpdatesOnly = true;
        Assert.NotEqual(empty, search); Assert.NotEqual(search, vm.EmptyMessage); Assert.Contains("updates", vm.EmptyMessage, StringComparison.OrdinalIgnoreCase); Assert.False(vm.CanClearSearch);
    }

    [Fact] public async Task RefreshReportsInventorySourceAndComparisonPhasesInOrder()
    {
        var phases = new List<RefreshPhase>(); var now = DateTimeOffset.UtcNow;
        var coordinator = new RefreshCoordinator(new SourceReader([App("a")]), new Resolver((_, _) => Task.FromResult(Result(now))), refreshCatalog: _ => Task.CompletedTask);
        await coordinator.RefreshAsync(CancellationToken.None, new Recorder(phases));
        Assert.Equal(new[] { RefreshPhase.Inventory, RefreshPhase.CatalogSource, RefreshPhase.CatalogComparison }, phases);
    }
    private sealed class Recorder(List<RefreshPhase> values) : IProgress<RefreshPhase> { public void Report(RefreshPhase value) => values.Add(value); }
    private sealed class Source(Func<CancellationToken, Task<InventorySnapshot>> read) : IInventorySource { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => read(ct); }
    private sealed class SourceReader(IReadOnlyList<InstalledApp>? apps = null) : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot(apps ?? [], [], DateTimeOffset.UtcNow)); }
    private sealed class Resolver(Func<InstalledApp, CancellationToken, Task<CatalogResult>> resolve) : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => resolve(app, ct); }
}
