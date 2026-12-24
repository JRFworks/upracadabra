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
            Assert.False(vm.ShowAdditionalApps);
            Assert.Equal(2, vm.AllAppsCount);
            Assert.Equal(3, vm.TotalCount);
            Assert.Equal(2, vm.VisibleApps.Count);
            vm.SearchText = "Fixture.Unmatched";
            Assert.Empty(vm.VisibleApps);
            Assert.Contains("1 hidden match", vm.EmptyMessage);
            vm.SearchText = "no such app";
            Assert.DoesNotContain("hidden", vm.EmptyMessage);
            vm.SearchText = "";
            vm.ShowAdditionalApps = true;
            Assert.Equal(3, vm.AllAppsCount);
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

    private static AppRow UnmatchedComponent(InstalledApp app) => new(app,
        new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture"),
        AppStatus.Unmatched, false);

    [Theory]
    [InlineData("Microsoft.NET.Native.Framework.2.2", "App framework")]
    [InlineData("Microsoft.Services.Store.Engagement", "App framework")]
    [InlineData("Microsoft.WinML.Intel.OpenVINO.EP.Framework.2", "Windows ML")]
    [InlineData("Microsoft.WinML.NVIDIA.TRT-RTX.EP.Framework.2", "Windows ML")]
    [InlineData("Microsoft.Teams.SlimCoreVdiFwk.win-x64.2025.12", "Teams runtime")]
    public void FrameworkLabelsKeepBothInstallsAndNeverClaimAnUpdateCheck(string package, string owner)
    {
        AppRow Example(string version)
        {
            var full = $"{package}_{version}_x64__8wekyb3d8bbwe";
            var key = @"MSIX\" + full;
            return UnmatchedComponent(new InstalledApp(full, "Framework", "", version, null, null, "", ["fixture"])
            {
                InstallerType = "msix", CatalogPackageId = key, PackageFamilyName = package.ToLowerInvariant() + "_8wekyb3d8bbwe",
                IdentityEvidence = [new("winget-msix", key, "Framework", "", version, "unknown", FullName: full)]
            });
        }
        var row = Example("1.0.0.0");
        var app = row.Installed;
        var witness = Assert.Single(app.IdentityEvidence);
        var vm = Model(row, Example("2.0.0.0"));
        Assert.Equal(2, vm.UnresolvedReasons["Windows or app components"]);
        Assert.Equal(2, vm.UnresolvedCount);
        Assert.Equal(2, vm.TotalCount);
        Assert.Empty(vm.AutomaticUpdateQueue);
        Assert.Equal(owner, InstalledComponent.Identify(row.Installed)!.Owner);
        Assert.Equal(owner == "App framework" ? "No update available" : owner, RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        foreach (var invalid in new[] { app with { PackageFamilyName = package + "_other" },
            app with { CatalogPackageId = "other" }, app with { Scope = "user" }, app with { InstalledVersion = "0.0.0.0" },
            app with { IdentityEvidence = [witness with { FullName = witness.FullName!.Replace("1.0.0.0", "2.0.0.0") }] },
            app with { IdentityEvidence = [witness with { Key = "other" }] }, app with { ConflictingVersions = true } })
            Assert.Null(InstalledComponent.Identify(invalid));
    }

    [Theory]
    [InlineData("Microsoft Teams Meeting Add-in for Microsoft Office", "Microsoft", "msi", "64", "Teams add-in")]
    [InlineData("Mozilla Maintenance Service", "Mozilla", "exe", "64", "Mozilla service")]
    [InlineData("Blackmagic RAW Common Components", "Blackmagic Design", "msi", "64", "Blackmagic RAW")]
    [InlineData("Windows SDK AddOn", "Microsoft Corporation", "msi", "32", "SDK component")]
    [InlineData("AURA Service", "ASUSTeK Computer Inc.", "exe", "32", "ASUS component")]
    [InlineData("ROG Live Service", "ASUS", "msi", "64", "ASUS component")]
    [InlineData("Intel(R) Chipset Device Software", "Intel(R) Corporation", "exe", "32", "Device software")]
    [InlineData("Realtek Audio Driver", "Realtek Semiconductor Corp.", "exe", "32", "Device software")]
    [InlineData("NVIDIA Graphics Driver 500.12", "NVIDIA Corporation", "exe", "64", "Device software")]
    public void ComponentGuidanceNeedsCorroboratingLocalEvidence(string name, string publisher, string type, string view, string owner)
    {
        var key = publisher == "Mozilla" ? "MozillaMaintenanceService" :
            "{00000000-1111-4111-8111-222222222222}" + (publisher == "NVIDIA Corporation" ? "_Display.Driver" : "");
        var local = $@"ARP\Machine\{(view == "64" ? "X64" : "X86")}\{key}";
        var app = new InstalledApp("fixture", name, publisher, "500.12", null, "machine", "", ["fixture"])
        {
            InstallerType = type, ProductCode = key.ToLowerInvariant(), CatalogPackageId = local,
            IdentityEvidence = [new("registry", key, name, publisher, "500.12", "machine", view),
                new("winget-arp", local, name, publisher, "500.12", "machine")]
        };
        var row = UnmatchedComponent(app);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(owner, RowPresentation.Status(row, now));
        Assert.False(RowPresentation.CanSayUpToDate(row, now));
        Assert.Equal(1, Model(row).UnresolvedReasons[owner == "Device software" ? owner : "Windows or app components"]);
        Assert.False(RowPresentation.CanReviewHere(row, now));
        if (owner is "ASUS component" or "SDK component" or "Blackmagic RAW")
        {
            var support = AppDetailsAction.ProductPage(row, now);
            Assert.Equal(owner switch
            {
                "ASUS component" => "www.asus.com", "SDK component" => "learn.microsoft.com", _ => "www.blackmagicdesign.com"
            }, support?.Host);
            Assert.Equal("https", support?.Scheme);
            Assert.Null(RowPresentation.GetPageUri(row, now));
            Assert.Null(AppDetailsAction.ProductPage(row with { IsStale = true }, now));
            Assert.Null(AppDetailsAction.ProductPage(row with { Catalog = row.Catalog with { IdentityConflict = true } }, now));
            Assert.Null(AppDetailsAction.ProductPage(row with { Installed = app with { Scope = "user" } }, now));
        }
        if (name == "Realtek Audio Driver") Assert.Equal(DetailRoute.WindowsUpdate, AppDetailsAction.For(row, now).Route);
        foreach (var invalid in new[] { app with { CatalogPackageId = "other" }, app with { Scope = "user" },
            app with { Publisher = "Different" }, app with { Name = "Different" }, app with { InstalledVersion = "0.1" },
            app with { IdentityEvidence = [app.IdentityEvidence[0]] }, app with { IdentityEvidenceIncomplete = true },
            app with { IdentityEvidence = [app.IdentityEvidence[0], app.IdentityEvidence[1] with { Key = "other" }] } })
            Assert.Null(InstalledComponent.Identify(invalid));
    }

    [Fact]
    public void SystemSignatureAndLocationExplainAWindowsAppWithoutClaimingItIsCurrent()
    {
        const string id = "Microsoft.TestComponent";
        const string family = id + "_8wekyb3d8bbwe";
        var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var path = Path.Combine(root, "SystemApps", family);
        Assert.True(Platform.Windows.CurrentUserPackageSource.IsSystemAppPath(path));
        Assert.False(Platform.Windows.CurrentUserPackageSource.IsSystemAppPath(Path.Combine(root, "SystemAppsOther", family)));
        Assert.False(Platform.Windows.CurrentUserPackageSource.IsSystemAppPath(Path.Combine(root, "SystemApps", "..", family)));
        var package = new InstalledIdentityEvidence("msix", family, id, "Microsoft", "1.0.0.0", "user",
            PublisherIdentity: "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
            FullName: id + "_1.0.0.0_x64__8wekyb3d8bbwe") { WindowsSystemApp = true };
        var app = new InstalledApp("fixture", "Demo", "", "1.0.0.0", "x64", "user", null, ["fixture"])
            { InstallerType = "msix", PackageFamilyName = family, IdentityEvidence = [package] };
        var now = DateTimeOffset.UtcNow;
        var row = new AppRow(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, now, "fixture"), AppStatus.Unmatched, false);
        Assert.Equal("Windows component", RowPresentation.Status(row, now));
        Assert.Equal(DetailRoute.WindowsUpdate, AppDetailsAction.For(row, now).Route);
        Assert.False(RowPresentation.CanSayUpToDate(row, now));
        Assert.Equal(1, Model(row).UnresolvedReasons["Windows or app components"]);
        Assert.DoesNotContain("WindowsSystemApp", System.Text.Json.JsonSerializer.Serialize(package));
        foreach (var witness in new[] { package with { WindowsSystemApp = false },
            package with { PublisherIdentity = "unknown" }, package with { Version = "2.0" } })
            Assert.Null(InstalledComponent.Identify(app with { IdentityEvidence = [witness] }));
    }

    [Fact]
    public void OnlyThePreviewSetupRegistrationIsLabeledWhenTheReleaseCheckHasNotRun()
    {
        const string key = "{D7A67FE3-EC90-4F6C-9E39-27EA940C0197}_is1";
        const string name = "Upracadabra! 1.2.3 preview";
        var now = DateTimeOffset.UtcNow;
        var app = new InstalledApp("fixture", name, "JRFworks", "1.2.3", null, "machine", null, ["fixture"])
        {
            InstallerType = "exe", ProductCode = key.ToLowerInvariant(),
            IdentityEvidence = [new("registry", key, name, "JRFworks", "1.2.3", "machine", "64")]
        };
        var row = new AppRow(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, now, "fixture"), AppStatus.Unmatched, false);
        Assert.Equal("Local preview", RowPresentation.Status(row, now));
        Assert.DoesNotContain("preview installer", RowDetailsFormatter.NextStep(row, now));
        Assert.Equal(DetailRoute.None, AppDetailsAction.For(row, now).Route);
        Assert.False(RowPresentation.CanSayUpToDate(row, now));
        foreach (var other in new[] { app with { ProductCode = "other" }, app with { Publisher = "other" },
            app with { IdentityEvidence = [] }, app with { InstalledVersion = "1.0" }, app with { ConflictingVersions = true } })
            Assert.NotEqual("Local preview", RowPresentation.Status(row with { Installed = other }, now));
    }

    [Fact]
    public void SavedAppCanRequestAScanWhenAnOldComparisonExpires()
    {
        var saved = ManualRow();
        var expired = saved.Catalog.DisplayLatest! with { State = ObservationState.Stale };
        saved = saved with { IsStale = true, Catalog = saved.Catalog with {
            DisplayLatest = expired, Observations = [expired], OfficialPageActions = [] } };
        var vm = Model(saved);
        vm.AllApps = true;
        var current = Assert.Single(vm.VisibleApps);
        var action = AppDetailsAction.For(current, DateTimeOffset.UtcNow);
        Assert.Equal(DetailRoute.Scan, action.Route);
        Assert.True(vm.CanUseDetailsAction(current, action));
        using (vm.TryBeginUpdateCommand()) Assert.False(vm.CanUseDetailsAction(current, action));
        Assert.False(vm.CanUseDetailsAction(current, action with { Route = DetailRoute.Page }));
        Assert.False(vm.CanUseDetailsAction(current, action with { Page = new("https://example.test/download") }));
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
