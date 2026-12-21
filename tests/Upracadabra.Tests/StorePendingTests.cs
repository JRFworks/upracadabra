using System.Collections.Concurrent;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StorePendingTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"store-cli-22608-{name}.txt"));
    private const string Clipchamp = "Clipchamp.Clipchamp_yxz26nhyzhsrt";
    private const string ClipName = "Microsoft Clipchamp";
    private static InstalledApp Package(string family, string name)
    {
        var original = StorePrecedenceTests.NativeRow().Installed;
        return original with { Identity = "family:" + family + ":user", Name = name, PackageFamilyName = family,
            IdentityEvidence = [original.IdentityEvidence[0] with { Key = family, Name = name, FullName = FullName(family) }] };
    }
    private static string FullName(string family) => family.Replace("_", "_1.0.0.0_x64__");
    private sealed class Reader : IStoreInstalledIdentityReader
    {
        public bool Current = true;
        public string? Publisher = "Microsoft Corporation";
        public string? WithoutStoreSignature;
        public Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken ct)
            => Task.FromResult<StoreInstalledIdentity?>(app.PackageFamilyName is { } family
                ? new(StoreIdentityKind.MsixFamily, family, FullName(family), "1.0.0.0", "user", "x64", app.Name,
                    StorePublisher: family == WithoutStoreSignature ? null : Publisher)
                : null);
        public Func<InstalledApp, CancellationToken, Task<bool>>? OnRead;
        public Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken ct)
            => OnRead?.Invoke(app, ct) ?? Task.FromResult(Current);
    }
    private sealed class Runner : IStoreCliRunner
    {
        public readonly ConcurrentQueue<StoreCliRequest> Requests = new();
        public string Help = Fixture("list-help");
        public string List = Fixture("list").Replace("2.0.0.0", "1.0.0.0");
        public string Name = "Microsoft Store";
        public bool Offer, Closed = true;
        public Func<string, CancellationToken, Task<StoreCliResult>>? Answer;
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            if (request.Operation == StoreCliOperation.Query && Answer is not null)
                return Answer(request.Identity!, ct);
            var text = request.Operation switch
            {
                StoreCliOperation.Help => Fixture("help"),
                StoreCliOperation.ScopedHelp => Fixture("scoped-help"),
                StoreCliOperation.PendingHelp => Help,
                StoreCliOperation.Pending => List,
                StoreCliOperation.Query when request.Identity == "9P1J8S7CCWWT" && Offer =>
                    $"Checking updates…\nChecking updates for {Name}…\n🔄 Update available for '{Name}'\n" +
                    "Would you like to apply the update? [y/n] (y):\nFailed to read input in non-interactive mode.",
                StoreCliOperation.Query => $"Checking updates…\n✅ '{Name}' is already up to date",
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new StoreCliResult(0, text) { InputClosed = Closed });
        }
    }
    private sealed class Inventory(params InstalledApp[] apps) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot(apps, [], DateTimeOffset.UtcNow));
    }
    private sealed class Catalog : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) =>
            Task.FromResult(new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "No native match"));
    }

    private sealed class ControlledRunner(Runner inner) : IStoreCliRunner
    {
        public TaskCompletionSource Requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Overlap;
        public async Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken token)
        {
            if (request.Operation == StoreCliOperation.Pending)
            {
                Requested.TrySetResult();
                await Release.Task.WaitAsync(token);
            }
            else if (request.Operation == StoreCliOperation.Query && !Release.Task.IsCompleted) Overlap = true;
            return await inner.RunAsync(request, token);
        }
    }

    [Fact]
    public void OnlyStoreListTimeOutsideComparisonCountsAsExtraWait()
    {
        var activity = new ScanActivity(2);
        var from = TimeSpan.FromSeconds(10);
        var end = TimeSpan.FromSeconds(20);
        Assert.Equal(TimeSpan.Zero, activity.ListWaitDuring(from, end));
        activity.SetReadingList(true, TimeSpan.FromSeconds(4));
        Assert.Equal(end - from, activity.ListWaitDuring(from, end));
        activity.SetReadingList(false, TimeSpan.FromSeconds(12));
        Assert.Equal(TimeSpan.FromSeconds(2), activity.ListWaitDuring(from, end));
        Assert.Equal(TimeSpan.Zero, activity.ListWaitDuring(TimeSpan.FromSeconds(13), end));
        Assert.Equal(TimeSpan.FromSeconds(8), activity.ListWaitDuring(TimeSpan.Zero, end));
    }

    [Fact]
    public async Task ListRunsAlongsideOtherSourcesThenOnlyMissingIdentitiesNeedAQuery()
    {
        var runner = new Runner { Name = ClipName, Offer = true };
        var control = new ControlledRunner(runner);
        var provider = new StoreUpdateProvider(control, new Reader());
        var native = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new RefreshCoordinator(new Inventory(
            Package(StorePrecedenceTests.Family, "Microsoft Store"), Package(Clipchamp, ClipName)),
            new StoreSupplementingResolver(new Catalog(), provider),
            refreshCatalog: _ => { native.TrySetResult(); return Task.CompletedTask; });
        var task = coordinator.RefreshAsync(default);
        try
        {
            await Task.WhenAll(native.Task, control.Requested.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(task.IsCompleted);
            Assert.True(SpinWait.SpinUntil(() => coordinator.StoreTally?.ReadingStoreList == true, TimeSpan.FromSeconds(5)));
            Assert.Null(coordinator.StoreTally!.CurrentApp);
            Assert.DoesNotContain(runner.Requests, r => r.Operation == StoreCliOperation.Query);
        }
        finally { control.Release.TrySetResult(); }
        var scan = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(control.Overlap);
        Assert.False(coordinator.StoreTally!.ReadingStoreList);
        Assert.Equal(2, coordinator.StoreTally.Completed);
        Assert.True(coordinator.LastTimings!.StoreWait >= TimeSpan.Zero);
        Assert.InRange(coordinator.LastTimings.StoreListWait, TimeSpan.Zero, coordinator.LastTimings.StoreWait);
        Assert.Equal(coordinator.LastTimings.StoreWait, coordinator.LastTimings.StoreListWait + coordinator.LastTimings.StoreAppWait);
        Assert.True(coordinator.LastTimings.Revalidation >= TimeSpan.Zero);
        Assert.Single(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
        Assert.Equal([Clipchamp, StoreCliProtocol.ClipchampId],
            runner.Requests.Where(r => r.Operation == StoreCliOperation.Query).Select(r => r.Identity));
        Assert.Equal(2, scan.Rows.Count);
        Assert.Equal(new StoreListSummary(2, 1), scan.StoreList);
        Assert.All(scan.Rows, r => Assert.True(RowPresentation.OpensStore(r, DateTimeOffset.UtcNow)));
        var vm = new MainWindowViewModel(coordinator);
        vm.SetSnapshot(scan);
        Assert.Contains("2 Store updates confirmed · matched 1 of 2 listed, 1 found individually", vm.StoreLimits);
        vm.SetSnapshot(scan with { StoreList = new(1, 1) });
        Assert.Contains("2 Store updates confirmed · 1 listed, 1 found individually", vm.StoreLimits);
        var withdrawn = StoreScanValidation.WithdrawOffers(scan, DateTimeOffset.UtcNow);
        vm.SetSnapshot(withdrawn);
        Assert.Contains("0 Store updates confirmed · matched 0 of 2 listed", vm.StoreLimits);
        Assert.DoesNotContain("found individually", vm.StoreLimits);
    }

    private sealed class NewerCatalog : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token)
        {
            var release = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Example.Tool", "2.0", "", "x64", "msi", null)
                { Scope = "user", IsApplicable = true };
            return Task.FromResult(new CatalogResult(MatchConfidence.High, CheckOutcome.Success, release,
                VersionRelation.Greater, DateTimeOffset.UtcNow, "Fixture") { InstalledCopy = NativeScanFixture.Copy(app, release) });
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitingForStoreNeverPublishesPartialResultsOrActions(bool cancel)
    {
        var app = new InstalledApp("Example.Tool", "Example tool", "Publisher", "1.0", "x64", "user", "", ["fixture"])
            { ProductCode = "Example.Tool", InstallerType = "msi" };
        var control = new ControlledRunner(new Runner());
        var coordinator = new RefreshCoordinator(new Inventory(app, Package(StorePrecedenceTests.Family, "Microsoft Store")),
            new StoreSupplementingResolver(new NewerCatalog(), new StoreUpdateProvider(control, new Reader())));
        var vm = new MainWindowViewModel(coordinator);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(vm.RefreshPhaseMessage) && vm.RefreshPhaseMessage == "Checking Microsoft Store updates...") ready.TrySetResult();
        };
        var scan = vm.RefreshAsync();
        try
        {
            await Task.WhenAll(ready.Task, control.Requested.Task).WaitAsync(TimeSpan.FromSeconds(6));
            Assert.True(SpinWait.SpinUntil(() => coordinator.StoreTally?.ReadingStoreList == true, TimeSpan.FromSeconds(5)));
            Assert.Empty(vm.DetectedUpdates);
            Assert.Null(coordinator.CommittedSnapshot);
            Assert.Empty(vm.VisibleApps);
            Assert.Empty(vm.AutomaticUpdateQueue);
            Assert.False(vm.AreUpdateActionsEnabled);
            if (cancel) vm.CancelRefresh();
        }
        finally { control.Release.TrySetResult(); }
        await scan.WaitAsync(TimeSpan.FromSeconds(6));
        if (cancel)
        {
            Assert.Null(coordinator.CommittedSnapshot);
            Assert.Empty(vm.VisibleApps);
        }
        else
        {
            Assert.NotNull(coordinator.CommittedSnapshot);
            Assert.True(coordinator.LastTimings!.StoreListWait > TimeSpan.Zero);
            Assert.Contains(vm.VisibleApps, r => r.Installed.Name == app.Name);
        }
    }

    [Fact]
    public async Task CancellationWhileListIsRunningCannotReleaseLateQueries()
    {
        var runner = new Runner();
        var control = new ControlledRunner(runner);
        var provider = new StoreUpdateProvider(control, new Reader());
        var coordinator = new RefreshCoordinator(new Inventory(Package(StorePrecedenceTests.Family, runner.Name)),
            new StoreSupplementingResolver(new Catalog(), provider));
        using var stop = new CancellationTokenSource();
        var task = coordinator.RefreshAsync(stop.Token);
        await control.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        control.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Null(coordinator.CommittedSnapshot);
        Assert.DoesNotContain(runner.Requests, r => r.Operation == StoreCliOperation.Query);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("empty")]
    [InlineData("ambiguous")]
    public async Task AnUnusableListNeverSuppressesIndividualChecks(string issue)
    {
        var runner = new Runner();
        if (issue == "invalid") runner.List = "Truncated output";
        if (issue == "empty") runner.List = "Checking for updates…\nNo updates found.";
        var provider = new StoreUpdateProvider(runner, new Reader());
        var scan = await new RefreshCoordinator(new Inventory(
            Package(StorePrecedenceTests.Family, runner.Name), Package("Other.App_0123456789abc", runner.Name)),
            new StoreSupplementingResolver(new Catalog(), provider)).RefreshAsync(default);
        Assert.Equal(2, runner.Requests.Count(r => r.Operation == StoreCliOperation.Query));
        Assert.Equal(0, scan.StoreList?.Matched);
        Assert.Equal(issue == "invalid" ? null : issue == "empty" ? 0 : 2, scan.StoreList?.Listed);
        Assert.All(scan.Rows, r => Assert.Equal(StoreCheckOutcome.Current, r.Catalog.Store?.Outcome));
    }

    [Fact]
    public async Task ATimeoutGetsOneFreshFamilyCheckWithoutRepeatingTheListOrProductQuery()
    {
        var calls = 0;
        var runner = new Runner
        {
            Answer = (id, _) => Task.FromResult(id != Clipchamp ? new StoreCliResult(0, "No evidence")
                : Interlocked.Increment(ref calls) == 1 ? new StoreCliResult(-1, "", TimedOut: true)
                : new StoreCliResult(0, $"Checking updates…\nChecking updates for {ClipName}…\n🔄 Update available for '{ClipName}'\n" +
                    "Would you like to apply the update? [y/n] (y):\nFailed to read input in non-interactive mode.") { InputClosed = true })
        };
        var coordinator = new RefreshCoordinator(new Inventory(
            Package(StorePrecedenceTests.Family, "Microsoft Store"), Package(Clipchamp, ClipName)),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, new Reader())));
        var scan = await coordinator.RefreshAsync(default);
        Assert.Equal(2, calls);
        Assert.Single(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
        Assert.Single(runner.Requests, r => r.Identity == "9P1J8S7CCWWT");
        Assert.Equal(new ScanTally(2, 2), coordinator.StoreTally);
        Assert.All(scan.Rows, r => Assert.True(RowPresentation.OpensStore(r, DateTimeOffset.UtcNow)));
        Assert.Single(scan.Rows, r => r.Catalog.Store!.FromPendingList);
        var vm = new MainWindowViewModel(coordinator);
        vm.SetSnapshot(scan);
        Assert.Contains("1 found individually", vm.StoreLimits);
        Assert.DoesNotContain("timed out", vm.StoreLimits);
        Assert.False(vm.PartialStoreScan);
    }

    [Fact]
    public async Task UnlistedStorePackagesGoFirstWithAtMostTwoScopedCallsAndEveryRegistrationIsKept()
    {
        const string other = "Other.Component_0123456789abc";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var runner = new Runner { Answer = async (_, token) =>
        {
            if (Interlocked.Increment(ref active) >= 2) entered.TrySetResult();
            await release.Task.WaitAsync(token);
            Interlocked.Decrement(ref active);
            return new(0, "Unknown");
        } };
        var apps = new[] { Package(other, "Component"), Package("Contoso.A_0123456789abc", "A"),
            Package("Contoso.B_0123456789abc", "B"), Package("Contoso.C_0123456789abc", "C") };
        var scan = new RefreshCoordinator(new Inventory(apps),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, new Reader { WithoutStoreSignature = other })))
            .RefreshAsync(default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref active) > 2, TimeSpan.FromMilliseconds(150)));
        }
        finally { release.TrySetResult(); }
        Assert.Equal(4, (await scan).Rows.Count);
        var queries = runner.Requests.Where(x => x.Operation == StoreCliOperation.Query).ToArray();
        Assert.Equal(4, queries.Length);
        Assert.DoesNotContain(queries.Take(2), r => r.Identity == other);
    }

    [Theory]
    [InlineData("timeout", 2)]
    [InlineData("changed", 1)]
    [InlineData("unconfirmed", 1)]
    [InlineData("malformed", 1)]
    [InlineData("failed", 1)]
    public async Task OnlyTransientTimeoutsForUnchangedSignedRegistrationsCanRetry(string problem, int expected)
    {
        var runner = new Runner { Answer = (_, _) => Task.FromResult(problem switch
        {
            "malformed" => new StoreCliResult(0, "unknown text"),
            "failed" => new StoreCliResult(-1, ""),
            _ => new StoreCliResult(-1, "", TimedOut: true)
        }) };
        var reader = new Reader { Current = problem != "changed" };
        if (problem == "unconfirmed") reader.Publisher = null;
        var coordinator = new RefreshCoordinator(new Inventory(Package("Contoso.App_0123456789abc", "Sample")),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, reader)));
        var scan = await coordinator.RefreshAsync(default);
        var row = Assert.Single(scan.Rows);
        Assert.Equal(expected, runner.Requests.Count(x => x.Operation == StoreCliOperation.Query));
        Assert.False(RowPresentation.OpensStore(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.CanReviewHere(row, DateTimeOffset.UtcNow));
        if (problem == "timeout")
        {
            var vm = new MainWindowViewModel(coordinator);
            vm.SetSnapshot(scan);
            Assert.Contains("1 Store check timed out", vm.StoreLimits);
            Assert.Contains("Check now", vm.StoreLimits);
            Assert.True(vm.PartialStoreScan);
            Assert.Contains("Check now", RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow));
            Assert.Equal(DetailRoute.Scan, AppDetailsAction.For(row, DateTimeOffset.UtcNow).Route);
        }
    }

    [Fact]
    public async Task APreviousOfferGetsPriorityForRecoveryButCannotOverrideAFreshResult()
    {
        const string family = StorePrecedenceTests.Family;
        var app = Package(family, "Microsoft Store");
        var prior = await new RefreshCoordinator(new Inventory(app),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(new Runner(), new Reader())))
            .RefreshAsync(default);
        var row = Assert.Single(prior.Rows);
        Assert.True(row.Catalog.Store!.FromPendingList);
        var cached = row with { IsStale = true, Catalog = row.Catalog with { Store = row.Catalog.Store with { IsCached = true } } };
        var others = Enumerable.Range(0, 8).Select(i => Package($"Contoso.Test{i}_0123456789abc", $"Sample {i}")).ToArray();
        var requests = new ConcurrentDictionary<string, int>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Runner { List = "Checking for updates…\nNo updates found.", Answer = async (id, ct) =>
        {
            int pass = requests.AddOrUpdate(id, 1, (_, count) => count + 1);
            if (id == family)
            {
                if (pass > 1) return new(0, "Checking updates…\n✅ 'Microsoft Store' is already up to date");
                await complete.Task.WaitAsync(ct);
            }
            else if (requests.Count(pair => pair.Key != family) == others.Length) complete.TrySetResult();
            return new(-1, "", TimedOut: true);
        } };
        var coordinator = new RefreshCoordinator(new Inventory([app, .. others]),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, new Reader())));
        coordinator.RestoreSnapshot(prior with { Rows = [cached] });
        var scan = await coordinator.RefreshAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(others.Length + 1, scan.Rows.Count);
        Assert.Equal(6, requests.Count(pair => pair.Value == 2));
        Assert.Equal(StoreCheckOutcome.Current, scan.Rows.Single(r => r.Catalog.Store?.QueryIdentity == family).Catalog.Store!.Outcome);
        Assert.DoesNotContain(scan.Rows, r => r.Catalog.Store!.Outcome == StoreCheckOutcome.UpdateAvailable);
        Assert.Single(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
        Assert.Contains(runner.Requests.Where(r => r.Operation == StoreCliOperation.Query).Take(2), r => r.Identity == family);
    }

    [Fact]
    public async Task TheSharedRetryWindowCannotExtendItselfForEachMissingPackage()
    {
        var clock = new ManualClock();
        var attempts = new ConcurrentDictionary<string, int>();
        var runner = new Runner { Answer = (id, _) =>
        {
            var count = attempts.AddOrUpdate(id, 1, (_, n) => n + 1);
            if (count > 1) clock.Advance(TimeSpan.FromSeconds(7));
            return Task.FromResult(new StoreCliResult(-1, "", TimedOut: true));
        } };
        var apps = Enumerable.Range(0, 8).Select(i => Package($"Contoso.Test{i}_0123456789abc", $"Sample {i}")).ToArray();
        var coordinator = new RefreshCoordinator(new Inventory(apps),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, new Reader(), clock)), timeProvider: clock);
        var result = await coordinator.RefreshAsync(default);
        Assert.Equal(8, result.Rows.Count);
        Assert.Equal(8, attempts.Count);
        Assert.Equal(2, attempts.Count(p => p.Value == 2));
        Assert.All(result.Rows, r => Assert.True(r.Catalog.Store!.TimedOut));
        Assert.Equal(new ScanTally(8, 8), coordinator.StoreTally);
    }

    [Fact]
    public async Task CancellingDuringTheExtraCheckDiscardsTheEntireRefresh()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var runner = new Runner { Answer = async (_, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1) return new(-1, "", TimedOut: true);
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        } };
        var coordinator = new RefreshCoordinator(new Inventory(Package("Contoso.App_0123456789abc", "Sample")),
            new StoreSupplementingResolver(new Catalog(), new StoreUpdateProvider(runner, new Reader())));
        using var stop = new CancellationTokenSource();
        var task = coordinator.RefreshAsync(stop.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Sample", coordinator.StoreTally?.RetryingStoreApp);
        }
        finally { stop.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Null(coordinator.CommittedSnapshot);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task FinalRegistrationReadsAreIndependentAndDoNotStartNewStoreQueries()
    {
        var reader = new Reader();
        var runner = new Runner { Name = ClipName, Offer = true };
        var provider = new StoreUpdateProvider(runner, reader);
        var scan = await new RefreshCoordinator(new Inventory(
            Package(StorePrecedenceTests.Family, "Microsoft Store"), Package(Clipchamp, ClipName)),
            new StoreSupplementingResolver(new Catalog(), provider)).RefreshAsync(default);
        Assert.Equal(2, scan.Rows.Count(StoreScanValidation.IsPackagedOffer));
        runner.Requests.Clear();
        var pair = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        reader.OnRead = async (app, token) =>
        {
            if (Interlocked.Increment(ref started) == 2) pair.TrySetResult();
            await pair.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            return app.PackageFamilyName == Clipchamp;
        };
        var checkedAgain = await provider.RevalidateAsync(scan, default);
        Assert.Equal(Clipchamp, Assert.Single(checkedAgain.Rows, StoreScanValidation.IsPackagedOffer).Installed.PackageFamilyName);
        Assert.Equal(0, checkedAgain.StoreList!.Matched);
        Assert.Empty(runner.Requests);

        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.OnRead = async (_, token) =>
        {
            checking.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var validation = provider.RevalidateAsync(scan, cancel.Token);
        await checking.Task.WaitAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validation);
        Assert.Equal(2, scan.Rows.Count(StoreScanValidation.IsPackagedOffer));
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task ChangedRegistrationWithdrawsAnEarlierListOffer()
    {
        var reader = new Reader();
        var runner = new Runner();
        var provider = new StoreUpdateProvider(runner, reader);
        var scan = await new RefreshCoordinator(new Inventory(Package(StorePrecedenceTests.Family, runner.Name)),
            new StoreSupplementingResolver(new Catalog(), provider)).RefreshAsync(default);
        Assert.True(Assert.Single(scan.Rows).Catalog.Store!.FromPendingList);
        reader.Current = false;
        var changed = await provider.RevalidateAsync(scan, default);
        var row = Assert.Single(changed.Rows);
        Assert.Equal(0, changed.StoreList!.Matched);
        Assert.False(changed.Complete);
        Assert.True(row.IsStale);
        Assert.False(RowPresentation.OpensStore(row, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task PendingOverridesCurrentWithStoreOnlyActionAndReportsUnmatchedCount()
    {
        var runner = new Runner();
        var provider = new StoreUpdateProvider(runner, new Reader());
        var preferences = new ScanPreferences();
        var coordinator = new RefreshCoordinator(new Inventory(Package(StorePrecedenceTests.Family, runner.Name)),
            new StoreSupplementingResolver(new Catalog(), provider), preferences: preferences);
        var scan = await coordinator.RefreshAsync(default);
        var row = Assert.Single(scan.Rows);
        Assert.Equal(new StoreListSummary(2, 1), scan.StoreList);
        Assert.Equal(StoreCheckOutcome.UpdateAvailable, StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow));
        Assert.Null(row.Catalog.Store!.OfferedVersion);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.HasNewerObservation(row, DateTimeOffset.UtcNow));
        Assert.Equal(new[] { "updates", "--apply", "false" }, Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Pending).Arguments());
        runner.Requests.Clear();
        preferences.Save(new(AtStartup: false, CheckStore: false));
        var next = await coordinator.RefreshAsync(default);
        Assert.Null(next.StoreList);
        Assert.Null(Assert.Single(next.Rows).Catalog.Store);
        Assert.Empty(runner.Requests);
        preferences.Save(new());
        var resumed = await coordinator.RefreshAsync(default);
        Assert.Equal(scan.StoreList, resumed.StoreList);
        Assert.Equal(StoreCheckOutcome.UpdateAvailable, StorePreferencePolicy.GetOpinion(Assert.Single(resumed.Rows), DateTimeOffset.UtcNow));
        Assert.Equal(new[] { "updates", "--apply", "false" }, Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Pending).Arguments());
    }

    [Theory]
    [InlineData("unsigned")][InlineData("publisher")][InlineData("version")][InlineData("name")]
    [InlineData("duplicate")][InlineData("changed")][InlineData("stale")][InlineData("ambiguous")]
    [InlineData("empty")][InlineData("contract")][InlineData("stdin")][InlineData("session")]
    public async Task UnprovenPendingRowsNeverChangeAResult(string problem)
    {
        var runner = new Runner();
        var reader = new Reader();
        switch (problem)
        {
            case "unsigned": reader.Publisher = null; break;
            case "publisher": reader.Publisher = "Other Company"; break;
            case "version": runner.List = Fixture("list"); break;
            case "name": runner.Name = "Store"; break;
            case "contract": runner.Help = runner.Help.Replace("If true", "If false"); break;
            case "empty": runner.List = "Checking for updates…\nNo updates found."; break;
            case "stdin": runner.Closed = false; break;
        }
        var provider = new StoreUpdateProvider(runner, reader);
        var app = Package(StorePrecedenceTests.Family, runner.Name);
        var original = await provider.CheckAsync(app, default);
        Assert.Equal(StoreCheckOutcome.Current, original.Outcome);
        var catalog = await new Catalog().ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, catalog with { Store = original }, DateTimeOffset.UtcNow);
        if (problem == "changed") reader.Current = false;
        if (problem == "ambiguous") await provider.CheckAsync(Package("Other.App_0123456789abc", runner.Name), default);
        if (problem == "stale") row = row with { IsStale = true };
        if (problem == "session") provider.Reset();
        var review = await provider.CompareAsync(problem == "duplicate" ? [row, row] : [row], default);
        Assert.Empty(review?.Offers ?? []);
        if (problem == "empty") Assert.Equal(0, review?.Summary.Listed);
        if (problem is "unsigned" or "contract") Assert.DoesNotContain(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
        if (problem == "ambiguous") Assert.Single(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
    }

    [Theory]
    [InlineData("Microsoft Corp.", true, true)]
    [InlineData("Microsoft Corporation", true, true)]
    [InlineData("Microsoft Corp.", false, false)]
    [InlineData("Unrelated", true, false)]
    [InlineData(null, true, false)]
    public async Task ClipchampUsesOnlyReviewedIdentityAndClosedInput(string? publisher, bool closed, bool offered)
    {
        var runner = new Runner { Name = ClipName, Offer = true, Closed = closed };
        var provider = new StoreUpdateProvider(runner, new Reader { Publisher = publisher });
        var result = await provider.CheckAsync(Package(Clipchamp, ClipName), default);
        Assert.Equal(offered ? StoreCheckOutcome.UpdateAvailable : StoreCheckOutcome.Current, result.Outcome);
        Assert.Equal(Clipchamp, result.QueryIdentity);
        Assert.Null(result.OfferedVersion);
        if (publisher?.StartsWith("Microsoft") == true)
        {
            var query = Assert.Single(runner.Requests, r => r.Identity == "9P1J8S7CCWWT");
            Assert.Equal(new[] { "update", "9P1J8S7CCWWT", "--apply", "false" }, query.Arguments());
            Assert.Contains("family Current", result.Reason);
        }
        else Assert.DoesNotContain(runner.Requests, r => r.Identity == "9P1J8S7CCWWT");
    }

    private const string BulkTitle = "Store-managed updates available for bulk installation";
    private const string BulkText = "These Store app updates can be installed together in a single operation.";
    private const string SingleTitle = "Store-managed update available";
    private const string SingleText = "This Store app update can be installed immediately.";
    private static string SingleHeading(string output)
        => output.Replace(BulkTitle, SingleTitle).Replace(BulkText, SingleText);
    private static string OneRow(string output)
        => string.Join("\n", output.Split('\n').Where(x => !x.Contains("XBOX")))
            .Replace("2 found", "1 found").Replace("the 2 Store", "the 1 Store");

    [Fact]
    public void SingleHeadingRequiresOneCompleteRecordAndBothMatchingLines()
    {
        var list = Fixture("list");
        var row = OneRow(list);
        var single = SingleHeading(row);
        var sample = new StoreCliResult(0, single) { InputClosed = true };
        Assert.Contains(SingleTitle, single);
        Assert.Contains(SingleText, single);
        Assert.Equal("Microsoft Store", Assert.Single(StoreCliProtocol.ParsePending(sample)!).Name);
        foreach (var invalid in new[] { SingleHeading(list), row.Replace(BulkTitle, SingleTitle),
            row.Replace(BulkText, SingleText), single.Replace("1 found", "2 found"),
            single.Replace("the 1 Store", "the 2 Store"), single.Replace("immediately.", "later.") })
            Assert.Null(StoreCliProtocol.ParsePending(sample with { Output = invalid }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneClipchampOfferIsVisibleEvenWhenBothIndividualCommandsSayCurrent(bool singleHeading)
    {
        var runner = new Runner { Name = ClipName };
        var singleOffer = OneRow(runner.List).Replace("Microsoft Store", ClipName);
        runner.List = singleHeading ? SingleHeading(singleOffer) : singleOffer;
        var provider = new StoreUpdateProvider(runner, new Reader { Publisher = "Microsoft Corp." });
        var app = Package(Clipchamp, ClipName);
        var assessment = await provider.CheckAsync(app, default);
        Assert.Contains("product 9P1J8S7CCWWT Current", assessment.Reason);
        var catalog = await new Catalog().ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, catalog with { Store = assessment }, DateTimeOffset.UtcNow);
        var review = await provider.CompareAsync([row], default);
        Assert.Equal(new StoreListSummary(1, 1), review!.Summary);
        var offer = Assert.Single(review.Offers);
        Assert.True(RowPresentation.OpensStore(offer, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(offer, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(offer, DateTimeOffset.UtcNow));

        var restart = offer with { FollowUp = PreviousUpdate.Restart };
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(DetailRoute.None, AppDetailsAction.For(restart, now).Route);
        Assert.Equal("Restart required", RowPresentation.Status(restart, now));
        Assert.False(RowPresentation.HasPageAction(restart, now));
        Assert.False(RowPresentation.OpensStore(restart, now));
        Assert.Null(RowPresentation.GetPageUri(restart, now));
    }

    [Fact]
    public void ConsoleContinuationsPreserveNamesAndPublishersButNeverSupplyVersions()
    {
        var text = Fixture("list").Replace("\r\n", "\n");
        var row = text.Split('\n').Single(x => x.Contains("Microsoft Store"));
        const string head = "│ Microsoft │ Microsoft │ 2.0.0.0 │ 2024-01-01 │";
        const string tail = "│ Store     │ Corporation │      │            │";
        var input = new StoreCliResult(0, text.Replace(row, head + "\n" + tail)) { InputClosed = true };
        var first = StoreCliProtocol.ParsePending(input)![0];
        Assert.Equal("Microsoft Store", first.Name);
        Assert.Equal("Microsoft Corporation", first.Publisher);
        foreach (var bad in new[] {tail, tail + "\n" + head, head + "\n│ Store │ Corporation │ 1.2.3.4 │ │",
            head + "\n│ │ │ │ │", head + "\n│ Store │ Corp… │ │ │", head + string.Concat(Enumerable.Repeat("\n" + tail, 4))})
            Assert.Null(StoreCliProtocol.ParsePending(input with { Output = text.Replace(row, bad) }));
    }

    [Fact]
    public void MalformedOrPartialListNeverCountsAsEvidence()
    {
        var sample = new StoreCliResult(0, Fixture("list")) { InputClosed = true };
        Assert.Equal(2, StoreCliProtocol.ParsePending(sample)?.Length);
        foreach (var changed in new[] { sample with { Truncated = true }, sample with { TimedOut = true },
            sample with { ExitCode = 1 }, sample with { Error = "warning" }, sample with { InputClosed = false },
            sample with { Output = sample.Output.Replace("2 found", "1 found") },
            sample with { Output = sample.Output.Replace("XBOX", "Microsoft Store") },
            sample with { Output = sample.Output.Replace("XBOX", "XB…") },
            sample with { Output = sample.Output.Replace("2024-01-01", "invalid") },
            sample with { Output = sample.Output + "\nextra" } })
            Assert.Null(StoreCliProtocol.ParsePending(changed));
        Assert.Throws<ArgumentException>(() => new StoreCliRequest(StoreCliOperation.Pending, Clipchamp).Arguments());
    }
}
