using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Xunit;

namespace Upracadabra.Tests;

public class InventoryConsolidationTests
{
    private const string Product = "{5D49B884-A9D0-4120-BA3D-6BA88E715183}";
    private static InstalledApp Registration(string view, string scope = "user", string version = "1.0") =>
        RegistryInventoryParser.Parse(new(Product, "Example", version, "Publisher", scope, view, false, @"C:\Example"))!;

    // WinGet includes the architecture in the package full name but not the scalar fields.
    private static InstalledApp Package(string arch, string version = "1.0.0.0")
    {
        const string family = "Example.Runtime_8wekyb3d8bbwe";
        var full = $"Example.Runtime_{version}_{arch}__8wekyb3d8bbwe";
        return new($"family:{family.ToLowerInvariant()}:", "Example Runtime", "Publisher", version,
            null, null, "", ["WinGet installed catalog"])
        {
            PackageFamilyName = family.ToLowerInvariant(), InstallerType = "msix", CatalogPackageId = @"MSIX\" + full,
            IdentityEvidence = [new("winget-msix", @"MSIX\" + full, "Example Runtime", "Publisher", version, "unknown", FullName:full)]
        };
    }

    private sealed class Reader(params InstalledApp[] apps) : IInventoryReader
    {
        public InstalledApp[] Apps = apps;
        public string[] Warnings = [];
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InventorySnapshot(Apps, Warnings, DateTimeOffset.UtcNow));
    }

    private sealed class Catalog : ICatalogResolver
    {
        public int Calls;
        public Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            bool newer = installed.CatalogPackageId?.Contains("_x86_") == true;
            return Task.FromResult(new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
                new("source", "Example.Runtime", newer ? "3.0.0.0" : installed.InstalledVersion!, "", "neutral", "msix", null),
                newer ? VersionRelation.Greater : VersionRelation.Equal, DateTimeOffset.UtcNow, "fixture"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullPackageNamesSurviveInEitherOrderAndOnlyTheRightCopyGetsAnUpdate(bool reverse)
    {
        var x86 = Package("x86");
        var x64 = Package("x64");
        var older = Package("x64", "0.9.0.0");
        var apps = new[]{x86, x86, x64, older};
        if (reverse) Array.Reverse(apps);
        var resolver = new Catalog();
        var coordinator = new RefreshCoordinator(new Reader(apps), resolver, new(Concurrency:1));
        var snapshot = await coordinator.RefreshAsync(default);
        Assert.Equal(3, resolver.Calls);
        Assert.Equal(new ScanTally(3,3), coordinator.Tally);
        Assert.Equal(3, snapshot.Rows.Count);
        Assert.Equal(3, snapshot.Rows.Select(MainWindowViewModel.RowKey).Distinct().Count());
        var vm = new MainWindowViewModel(coordinator) { AllApps = true };
        vm.SetSnapshot(snapshot);
        Assert.Equal(3, vm.TotalCount);
        Assert.Equal(3, vm.VisibleApps.Count);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("Example Runtime (x86)", RowPresentation.Title(Assert.Single(vm.DetectedUpdates), now));
        Assert.Equal(x86.CatalogPackageId, Assert.Single(vm.DetectedUpdates).Installed.CatalogPackageId);
        vm.SelectedKey = InstalledInstanceKey.For(x64);
        Assert.Equal(x64.CatalogPackageId, vm.SelectedRow?.Installed.CatalogPackageId);
        Assert.Equal("Example Runtime (x64)", RowPresentation.Title(vm.SelectedRow!,now));
        Assert.Null(vm.SelectedRow!.Installed.Architecture);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, vm.SelectedRow?.Status);
        Assert.Empty(vm.AutomaticUpdateQueue);
    }

    [Fact]
    public async Task SameMachineProductInDifferentViewsSurvivesFailedInventoryAndRecovery()
    {
        var a = Registration("32","machine");
        var b = Registration("64","machine");
        var reader = new Reader(a,b);
        var coordinator = new RefreshCoordinator(reader, new Catalog());
        Assert.Equal(2, (await coordinator.RefreshAsync(default)).Rows.Count);
        reader.Apps = [b];
        reader.Warnings = ["One view unavailable"];
        var partial = await coordinator.RefreshAsync(default);
        Assert.Equal(2, partial.Rows.Count);
        Assert.Equal(InstalledInstanceKey.For(a), MainWindowViewModel.RowKey(Assert.Single(partial.Rows,r=>r.IsStale)));
        Assert.Equal(InstalledInstanceKey.For(b), MainWindowViewModel.RowKey(Assert.Single(partial.Rows,r=>!r.IsStale)));
        reader.Warnings = [];
        Assert.Equal(InstalledInstanceKey.For(b), MainWindowViewModel.RowKey(Assert.Single((await coordinator.RefreshAsync(default)).Rows)));
    }

    [Fact]
    public async Task IdenticalUserProductMirrorsCollapseBeforeLookupsAndKeepBothViews()
    {
        var a = Registration("32");
        var b = Registration("64");
        var merged = Assert.Single(InventoryReader.Merge([a,b]));
        Assert.Equal(new[]{"32","64"}, merged.IdentityEvidence.Select(w=>w.View).Order());
        Assert.Equal(2, merged.Origins.Count);
        Assert.Null(merged.Architecture);
        Assert.Equal(InstalledInstanceKey.For(merged), InstalledInstanceKey.For(Assert.Single(InventoryReader.Merge([b,a]))));
        Assert.True(Upracadabra.Core.Store.DesktopStorePolicy.IsEligible(merged));
        var catalog = new Catalog();
        var scan = new RefreshCoordinator(new Reader(merged,merged), catalog);
        Assert.Single((await scan.RefreshAsync(default)).Rows);
        Assert.Equal(new ScanTally(1,1), scan.Tally);
        Assert.Equal(1, catalog.Calls);
    }

    private sealed class Source(params InstalledApp[] records) : IInventorySource
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InventorySnapshot(records, [], DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task WinGetAndBothUserGuidViewsHaveOneOwnerAndOneCheck()
    {
        var a = Registration("32");
        var b = Registration("64");
        var key = @"ARP\User\X64\" + Product;
        var winget = b with { Origins = ["WinGet installed catalog"], CatalogPackageId = key, Channel = "",
            InstallerType = "exe", IdentityEvidence = [new("winget-arp",key,b.Name,b.Publisher,b.InstalledVersion,"user")] };
        var catalog = new Catalog();
        var coordinator = new RefreshCoordinator(new InventoryReader([new Source(winget), new Source(a,b)]), catalog);
        var row = Assert.Single((await coordinator.RefreshAsync(default)).Rows);
        Assert.Equal(3, row.Installed.IdentityEvidence.Count);
        Assert.Equal(3, coordinator.LastTimings!.SourceRecords);
        Assert.Equal(1, coordinator.LastTimings.Installations);
        Assert.Equal(1, catalog.Calls);
        Assert.Equal(key, row.Installed.CatalogPackageId);
        Assert.Equal(new ScanTally(1,1), coordinator.Tally);
        Assert.True(Upracadabra.Core.Store.DesktopStorePolicy.IsEligible(row.Installed));
    }

    [Fact]
    public async Task MissingWitnessDoesNotAllowOneLocalIdToOverwriteAnother()
    {
        var a = Package("x86") with { IdentityEvidence = [], IdentityEvidenceIncomplete = true };
        var b = Package("x64") with { IdentityEvidence = [], IdentityEvidenceIncomplete = true };
        var scan = new RefreshCoordinator(new Reader(a,b), new Catalog());
        var rows = (await scan.RefreshAsync(default)).Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Select(MainWindowViewModel.RowKey).Distinct().Count());
        Assert.All(rows, row=>Assert.False(Upracadabra.Core.AppUpdates.AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow)));
    }

    private sealed class InstalledCopyCatalog : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken ct)
        {
            var offered = installed.IdentityEvidence.Single().Key.Contains(@"\X86\");
            var target = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Fixture.App", offered ? "2.0" : "1.0",
                "", "neutral", "exe", null) { Scope="machine" };
            var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, target,
                offered ? VersionRelation.Greater : VersionRelation.Equal, DateTimeOffset.UtcNow, "fixture");
            return Task.FromResult(offered ? result with { InstalledCopy=NativeScanFixture.Copy(installed,target) } : result);
        }
    }

    [Fact]
    public async Task OnlyTheConfirmedLocalRegistrationIsOfferedForAutomaticUpdate()
    {
        InstalledApp Copy(string view)
        {
            string local = $@"ARP\Machine\{view}\{Product}";
            return new($"product:{Product}:machine", "Example", "Publisher", "1.0", null, "machine", "", ["WinGet installed catalog"])
            {
                ProductCode=Product, CatalogPackageId=local, InstallerType="exe",
                IdentityEvidence=[new("winget-arp",local,"Example","Publisher","1.0","machine")]
            };
        }
        var first=Copy("X86");
        var second=Copy("X64");
        var scan=new RefreshCoordinator(new Reader(first,second,first),new InstalledCopyCatalog(),new(Concurrency:1));
        var vm=new MainWindowViewModel(scan){AllApps=true};
        vm.SetSnapshot(await scan.RefreshAsync(default));
        Assert.Equal(2, vm.TotalCount);
        var update=Assert.Single(vm.AutomaticUpdateQueue);
        Assert.Equal(first.CatalogPackageId,update.Installed.CatalogPackageId);
        Assert.Equal("32-bit registry",update.InstallationLabel);
        Assert.True(vm.CanApplyUpdate(update));
        var other=Assert.Single(vm.VisibleApps,row=>row.Installed.CatalogPackageId==second.CatalogPackageId);
        Assert.Equal("64-bit registry",other.InstallationLabel);
        Assert.False(vm.CanApplyUpdate(other));
        Assert.False(vm.CanApplyUpdate(update with { Installed=other.Installed }));
    }

    [Fact]
    public async Task CacheKeepsSeparateInstancesWithoutPersistingDisplayLabels()
    {
        var coordinator = new RefreshCoordinator(new Reader(Package("x86"),Package("x64")), new Catalog());
        var snapshot = await coordinator.RefreshAsync(default);
        var folder = Directory.CreateTempSubdirectory("inventory-instances-");
        try
        {
            var cache = new SnapshotCache(folder.FullName);
            var vm = new MainWindowViewModel(coordinator) { AllApps=true };
            vm.SetSnapshot(snapshot);
            Assert.All(vm.VisibleApps, row => Assert.NotNull(row.InstallationLabel));
            await cache.SaveAsync(snapshot with { Rows=vm.VisibleApps },default);
            var reloaded = await cache.LoadAsync(default);
            Assert.NotNull(reloaded);
            Assert.All(reloaded.Rows, row => { Assert.True(row.IsStale); Assert.Null(row.InstallationLabel); });
            Assert.Equal(vm.VisibleApps.Select(MainWindowViewModel.RowKey),reloaded.Rows.Select(MainWindowViewModel.RowKey));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task SameProductCodeCannotBridgeDifferentEvidence()
    {
        var first = Registration("32");
        var second = Registration("64");
        foreach (var other in new[]{ Registration("64",version:"2.0"), Registration("64","machine"),
            second with {IdentityEvidenceIncomplete=true}, second with {Publisher="Other"},
            second with {IdentityEvidence=[second.IdentityEvidence.Single() with {PayloadRoot=@"D:\Other"}]} })
        {
            var coordinator = new RefreshCoordinator(new Reader(first,other), new Catalog());
            Assert.Equal(2,(await coordinator.RefreshAsync(default)).Rows.Count);
        }
    }

    private sealed class PendingStore : IStoreUpdateProvider, IStoreListReader
    {
        public void Reset(CancellationToken cancellationToken = default) { }
        public Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken ct) =>
            Task.FromResult(new StoreAssessment(StoreCheckOutcome.Unknown, "fixture", "unknown",
                Upracadabra.Core.AppUpdates.UpdatePlanningRequest.Fingerprint(app), StoreIdentityKind.MsixFamily,
                app.PackageFamilyName!, app.CatalogPackageId!, app.InstalledVersion!, "user", "unknown", DateTimeOffset.UtcNow, "fixture"));

        public Task<StoreListReview?> CompareAsync(IReadOnlyList<AppRow> rows, CancellationToken ct)
        {
            var match = rows.Single(row => row.Installed.CatalogPackageId!.Contains("_x64_"));
            var offered = match with { Catalog = match.Catalog with { Evidence = "pending match" } };
            return Task.FromResult<StoreListReview?>(new(new(1,1),[offered]));
        }
    }

    [Fact]
    public async Task PendingListOnlyReplacesItsOwnRegistration()
    {
        var scan = new RefreshCoordinator(new Reader(Package("x86"),Package("x64")),
            new StoreSupplementingResolver(new Catalog(),new PendingStore()));
        var snapshot = await scan.RefreshAsync(default);
        Assert.Equal(new StoreListSummary(1,1),snapshot.StoreList);
        Assert.Equal(2,snapshot.Rows.Count);
        Assert.Equal("pending match",Assert.Single(snapshot.Rows,r=>r.Installed.CatalogPackageId!.Contains("_x64_")).Catalog.Evidence);
        var sibling = Assert.Single(snapshot.Rows,r=>r.Installed.CatalogPackageId!.Contains("_x86_"));
        Assert.Equal("fixture",sibling.Catalog.Evidence);
        Assert.Equal(AppStatus.UpdateAvailable,sibling.Status);
    }

    private sealed class SlowCatalog : ICatalogResolver
    {
        public async Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken ct)
        {
            if (installed.CatalogPackageId!.Contains("_x64_")) await Task.Delay(Timeout.Infinite,ct);
            return await new Catalog().ResolveAsync(installed,ct);
        }
    }

    [Fact]
    public async Task TimeoutKeepsCompletedUpdateAndOnlyMarksThePendingSiblingUnchecked()
    {
        var scan = new RefreshCoordinator(new Reader(Package("x86"),Package("x64")), new SlowCatalog(),
            new(Concurrency:1,TotalBudget:TimeSpan.FromSeconds(1)));
        var result = await scan.RefreshAsync(default);
        Assert.False(result.Complete);
        Assert.Equal(2,result.Rows.Count);
        Assert.Contains("_x86_",Assert.Single(result.Rows,row=>row.Status==AppStatus.UpdateAvailable).Installed.CatalogPackageId);
        Assert.Contains("_x64_",Assert.Single(result.Rows,row=>row.Status==AppStatus.NotChecked).Installed.CatalogPackageId);
    }
}
