using System.Globalization;
using System.Windows;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Core.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class FrameworkPresentationRegressionTests
{
    private static readonly Uri Page = new("https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads");

    [Theory]
    [InlineData(VersionRelation.Equal, InstalledCopyState.Unknown)]
    [InlineData(VersionRelation.Less, InstalledCopyState.DifferentCopy)]
    [InlineData(VersionRelation.Unknown, InstalledCopyState.Missing)]
    [InlineData(VersionRelation.Equal, InstalledCopyState.Ambiguous)]
    [InlineData(VersionRelation.Less, InstalledCopyState.Failed)]
    public void UnresolvedTargetDoesNotTurnNonUpdateMetadataIntoAnAvailableDownload(
        VersionRelation relation, InstalledCopyState state)
    {
        var now = DateTimeOffset.UtcNow;
        var app = Framework("Microsoft.WindowsAppRuntime.2", "2.5.1.0");
        var result = Observation(app, "2.4.0", relation, state, now);
        var row = AppStatusEvaluator.Evaluate(app, result, now);

        Assert.False(RowPresentation.HasNewerObservation(row, now));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row, now));
        Assert.False(RowPresentation.HasPageAction(row, now));
        Assert.Equal(state == InstalledCopyState.Failed ? "Check failed" : relation == VersionRelation.Unknown ? "Version unverified" : "No update available", RowPresentation.Status(row, now));
        Assert.Equal(Visibility.Collapsed, Convert(row, "AvailableVisible"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "PageActionVisible"));
        var details = RowDetailsFormatter.Format(row);
        Assert.StartsWith(state == InstalledCopyState.Failed ? "The installed update check failed."
            : relation == VersionRelation.Equal ? "No newer release was found in the catalog."
            : relation == VersionRelation.Less ? "The installed version is newer than the catalog entry."
            : "An update could not be confirmed from the available information.", details);
        Assert.Contains("Installed: 2.5.1.0", details);
        Assert.Contains("Latest in catalog: 2.4.0", details);
        Assert.Contains(Page.AbsoluteUri, details);

        var vm = Model(row);
        Assert.Single(vm.VisibleApps);
        Assert.Equal(0, vm.UpdateCount);
        vm.UpdatesOnly = true;
        Assert.Empty(vm.VisibleApps);
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _));
        vm.StopDependencyChecks();
    }

    [Theory]
    [InlineData("Microsoft.VCLibs.140.00", "14.0.33519.0")]
    [InlineData("Microsoft.VCLibs.140.00.UWPDesktop", "14.0.33728.0")]
    public void EqualUwpRuntimeReferenceIsNotAnUpdateAction(string family, string version)
    {
        var now = DateTimeOffset.UtcNow;
        var app = Framework(family, version);
        var row = AppStatusEvaluator.Evaluate(app, Observation(app, version, VersionRelation.Equal,
            InstalledCopyState.Missing, now), now);
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row, now));
        Assert.False(RowPresentation.HasPageAction(row, now));
        Assert.False(RowPresentation.HasNewerObservation(row, now));
        Assert.Equal("No update available", RowPresentation.Status(row, now));
        Assert.Contains(version, RowDetailsFormatter.Format(row));
    }

    [Fact]
    public void GenuinelyNewerCatalogObservationKeepsPublisherUpdateOptions()
    {
        var now = DateTimeOffset.UtcNow;
        var app = Framework("Fixture.App", "2.4.0");
        var row = AppStatusEvaluator.Evaluate(app, Observation(app, "2.5.1", VersionRelation.Greater,
            InstalledCopyState.Unknown, now), now);
        Assert.True(RowPresentation.HasVisibleAvailableVersion(row, now));
        Assert.True(RowPresentation.HasPageAction(row, now));
        Assert.Equal("Update options", RowPresentation.PageActionLabel(row, now));
        var vm = Model(row);
        Assert.Equal(1, vm.UpdateCount);
        vm.StopDependencyChecks();
    }

    [Theory]
    [InlineData("1.1", "1005.616.1651.0", "1.1.5")]
    [InlineData("1.5", "5001.373.1736.0", "1.5.250108002")]
    [InlineData("1.6", "6000.519.329.0", "1.6.250602001")]
    [InlineData("1.7", "7000.785.2325.0", "1.7.250606001")]
    [InlineData("1.8", "8000.994.2142.0", "1.8.260529006")]
    public async Task FrameworkPackageBuildIsNotNumericallyComparedToSdkRelease(
        string familyLine, string rawVersion, string catalogVersion)
    {
        var app = Framework("Microsoft.WindowsAppRuntime." + familyLine, rawVersion);
        var catalog = new Catalog(app, catalogVersion);
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal(VersionRelation.Unknown, result.Relation);
        Assert.False(result.CandidatesComparable);
        Assert.NotEqual(AppStatus.InstalledNewer, row.Status);
        Assert.Equal("Version unverified", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.StartsWith("No update could be confirmed: Windows and the catalog use different version formats for this framework.", RowDetailsFormatter.Format(row));
        Assert.Contains(rawVersion, RowDetailsFormatter.Format(row));
        Assert.Contains(catalogVersion, RowDetailsFormatter.Format(row));
    }

    [Fact]
    public async Task ExactNativeMappingCanCompareTheSdkVersionSeries()
    {
        var app = Framework("Microsoft.WindowsAppRuntime.1.8", "8000.994.2142.0");
        var result = await new ProviderCatalogResolver(new Catalog(app, "1.8.1", "1.8.0"), [], [])
            .ResolveAsync(app, default);
        Assert.True(result.CandidatesComparable);
        Assert.Equal(VersionRelation.Greater, result.Relation);
        Assert.Equal("8000.994.2142.0", app.InstalledVersion);
        Assert.Equal("1.8.0", result.InstalledCopy!.MappedInstalledVersion);
    }

    [Fact]
    public async Task SameVersionSeriesInRuntimeTwoRetainsOlderCatalogEvidence()
    {
        var app = Framework("Microsoft.WindowsAppRuntime.2", "2.5.1.0");
        var result = await new ProviderCatalogResolver(new Catalog(app, "2.4.0"), [], [])
            .ResolveAsync(app, default);
        Assert.True(result.CandidatesComparable);
        Assert.Equal(VersionRelation.Less, result.Relation);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal("No update available", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.StartsWith("The installed version is newer than the catalog entry.", RowDetailsFormatter.Format(row));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("1.7.0", "1.8.1")]
    [InlineData("8000.994.2142.0", "1.8.1")]
    [InlineData("1.8.0", "2.0.0")]
    [InlineData(null, "1.8.1")]
    public async Task MappingAndCandidateMustBothBelongToTheExactFrameworkSeries(string? mapped, string candidate)
    {
        var app = Framework("Microsoft.WindowsAppRuntime.1.8", "8000.994.2142.0");
        var result = await new ProviderCatalogResolver(new Catalog(app, candidate, mapped), [], [])
            .ResolveAsync(app, default);
        Assert.False(result.CandidatesComparable);
        Assert.Equal(VersionRelation.Unknown, result.Relation);
    }

    [Theory]
    [InlineData("Microsoft.WindowsAppRuntime.1.8_otherpublisher")]
    [InlineData("Other.WindowsAppRuntime.1.8_8wekyb3d8bbwe")]
    [InlineData(null)]
    public void DisplayNameAloneCannotActivateFrameworkVersionRules(string? family)
    {
        var app = Framework("Microsoft.WindowsAppRuntime.1.8", "8000.994.2142.0")
            with { PackageFamilyName = family };
        Assert.Null(WindowsAppRuntimeVersionPolicy.RequiredSeries(app));
    }
    [Theory]
    [InlineData(VersionRelation.Greater, true)]
    [InlineData(VersionRelation.Equal, false)]
    [InlineData(VersionRelation.Less, false)]
    [InlineData(VersionRelation.Unknown, false)]
    public void LegacyPageCommandAndVisibleActionUseTheSameNewerReleaseGate(VersionRelation relation, bool expected)
    {
        var now = DateTimeOffset.UtcNow;
        var app = Framework("Fixture.App", "2.4.0");
        var result = Observation(app, "2.5.1", relation, InstalledCopyState.Unknown, now)
            with { Observations = [], OfficialPageActions = [], DisplayLatest = null };
        var row = AppStatusEvaluator.Evaluate(app, result, now);
        Assert.Equal(expected, RowPresentation.HasPageAction(row, now));
        Assert.Equal(expected ? Visibility.Visible : Visibility.Collapsed, Convert(row, "PageActionVisible"));
        var vm = Model(row);
        Assert.Equal(expected, vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out var page));
        Assert.Equal(expected ? Page : null, page);
        vm.StopDependencyChecks();
    }
    [Theory]
    [InlineData("2.7.0", 0)]
    [InlineData("2.7.2", 0)]
    [InlineData("2.8.0", 1)]
    public void RuntimeTwoUsesNewestRegisteredVersionForOneManualOffer(string target, int offers)
    {
        var versions = new[] { "2.5.1.0", "2.6.5.0", "2.3.0.0", "2.7.2.0", "2.6.4.0", "2.7.0.0", "2.3.1.0", "2.4.0.0" };
        var rows = versions.Select(v => RuntimeRow(v, target)).ToArray();
        var vm = Model(rows);
        foreach (var order in new[] { rows, rows.Reverse().ToArray() })
        {
            vm.SetSnapshot(new(order, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
            vm.AllApps = true;
            Assert.Equal(8, vm.TotalCount);
            Assert.Equal("2.7.2.0", vm.VisibleApps.First().Installed.InstalledVersion);
            Assert.Equal(8, vm.VisibleApps.Select(MainWindowViewModel.RowKey).Distinct().Count());
            Assert.Equal(offers, vm.UpdateCount);
            Assert.Equal(offers, vm.DetectedUpdates.Count);
            Assert.Empty(vm.AutomaticUpdateQueue);
            var old = vm.VisibleApps.Single(r => r.Installed.InstalledVersion == "2.5.1.0");
            Assert.Equal("Shared runtime", RowPresentation.Status(old, DateTimeOffset.UtcNow));
            Assert.Contains("2.7.2.0", RowDetailsFormatter.Summary(old, DateTimeOffset.UtcNow));
            Assert.Equal(Visibility.Collapsed, Convert(old, "AvailableVisible"));
            Assert.Equal(Visibility.Collapsed, Convert(old, "PageActionVisible"));
            Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(old), out _));
            vm.UpdatesOnly = true;
            Assert.Equal(offers, vm.VisibleApps.Count);
            if (offers == 1)
            {
                var latest = vm.VisibleApps.Single();
                Assert.Equal("2.7.2.0", latest.Installed.InstalledVersion);
                Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(latest), out var page));
                Assert.Equal(Page, page);
            }
        }
        vm.StopDependencyChecks();
    }

    [Fact]
    public void FrameworkActionsStaySeparateAcrossArchitecturesAndReappearWhenTheNewerCopyIsGone()
    {
        var x64 = RuntimeRow("2.5.1.0", "2.7.0");
        var newer = RuntimeRow("2.7.0.0", "2.7.0");
        var x86 = RuntimeRow("2.4.0.0", "2.7.0", "x86");
        var vm = Model(x64, newer, x86);
        Assert.Equal("2.4.0.0", Assert.Single(vm.DetectedUpdates).Installed.InstalledVersion);
        var previous = vm.VisibleApps.Where(r => r.Installed.InstalledVersion != "2.7.0.0").ToArray();
        vm.SetSnapshot(new(previous, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        Assert.Equal(2, vm.UpdateCount);
        vm.StopDependencyChecks();
    }

    [Fact]
    public void AnExactStoreOfferIsNeverHiddenByAnotherFrameworkRegistration()
    {
        var old = RuntimeRow("2.5.1.0", "2.7.0");
        var app = old.Installed;
        var now = DateTimeOffset.UtcNow;
        var store = new StoreAssessment(StoreCheckOutcome.UpdateAvailable, StorePreferencePolicy.RuleId,
            "22611.1401.10.0", UpdatePlanningRequest.Fingerprint(app), StoreIdentityKind.MsixFamily,
            app.PackageFamilyName!, app.IdentityEvidence.Single().FullName!, app.InstalledVersion!,
            "user", "x64", now, "Synthetic Store offer");
        var offer = AppStatusEvaluator.Evaluate(app, old.Catalog with { Store = store }, now);
        var vm = Model(offer, RuntimeRow("2.7.2.0", "2.7.0"));
        Assert.True(RowPresentation.OpensStore(Assert.Single(vm.DetectedUpdates), now));
        Assert.Empty(vm.AutomaticUpdateQueue);
        vm.StopDependencyChecks();
    }

    [Fact]
    public void IncompleteOrUnrelatedEvidenceCannotHideAFrameworkOffer()
    {
        var old = RuntimeRow("2.5.1.0", "2.7.0");
        var newer = RuntimeRow("2.7.2.0", "2.7.0");
        var app = newer.Installed;
        var catalog = newer.Catalog;
        foreach (var other in new[] {
            newer with { IsStale = true },
            newer with { Installed = app with { IdentityEvidenceIncomplete = true } },
            newer with { Installed = app with { IdentityEvidence = [] } },
            newer with { Installed = app with { CatalogPackageId = old.Installed.CatalogPackageId } },
            newer with { Installed = app with { ConflictingVersions = true } },
            newer with { Installed = app with { PackageFamilyName = "Microsoft.WindowsAppRuntime.2_otherpublisher" } },
            newer with { Installed = app with { Scope = "machine" } },
            newer with { Installed = app with { Channel = "preview" } },
            newer with { Catalog = catalog with { IdentityConflict = true } },
            newer with { Catalog = catalog with { Latest = catalog.Latest! with { SourceId = "other" } } },
            RuntimeRow("2.7.2.0", "2.6.0")
        })
        {
            var vm = Model(old, other);
            Assert.Equal(old.Installed, Assert.Single(vm.DetectedUpdates).Installed);
            vm.StopDependencyChecks();
        }
    }

    private static AppRow RuntimeRow(string version, string target, string arch = "x64")
    {
        const string name = "Microsoft.WindowsAppRuntime.2";
        const string family = name + "_8wekyb3d8bbwe";
        var full = $"{name}_{version}_{arch}__8wekyb3d8bbwe";
        var key = @"MSIX\" + full;
        var app = new InstalledApp("family:" + family + ":", name, "", version, null, null, "", ["WinGet installed catalog"])
        {
            CatalogPackageId = key, PackageFamilyName = family, InstallerType = "msix",
            IdentityEvidence = [new("winget-msix", key, name, "", version, "unknown", FullName: full)]
        };
        var now = DateTimeOffset.UtcNow;
        var catalog = Observation(app, target, NumericReleaseVersion.Compare(target, version), InstalledCopyState.Ambiguous, now);
        return AppStatusEvaluator.Evaluate(app, catalog with { Latest = catalog.Latest! with { Architecture = "unknown" } }, now);
    }

    // Published release pairs. No runtime, registry or network access in these tests.
    private static AppRow Retained(string build = "7000.522.1444.0", string target = "1.7.3", string arch = "x64")
    {
        const string name = "Microsoft.WindowsAppRuntime.1.7";
        var full = $"{name}_{build}_{arch}__8wekyb3d8bbwe";
        var key = @"MSIX\" + full;
        var app = new InstalledApp("sample:" + full, name, "", build, null, null, "", ["fixture"])
        {
            CatalogPackageId = key, PackageFamilyName = name + "_8wekyb3d8bbwe", InstallerType = "msix",
            IdentityEvidence = [new("winget-msix", key, name, "", build, "unknown", FullName: full)]
        };
        var catalog = Observation(app, target, VersionRelation.Unknown, InstalledCopyState.Ambiguous, DateTimeOffset.UtcNow);
        var binding = catalog.NativeBinding! with { BindIdentityEvidence = true, InstalledName = app.Name,
            InstalledPublisher = app.Publisher, IdentityEvidence = app.IdentityEvidence, ObservedChannels = app.ObservedChannels };
        return new(app, catalog with
        {
            Latest = catalog.Latest! with { Architecture = "unknown" },
            CandidatesComparable = false,
            NativeBinding = binding,
            Observations = [catalog.Observations[0] with { Binding = binding }],
            InstalledCopy = catalog.InstalledCopy! with { RawLocalVersion = null }
        }, AppStatus.UnknownVersion, false);
    }

    [Fact]
    public void ExactPublishedBuildExplainsSideBySideVersionsWithoutChangingInventoryOrAuthority()
    {
        var newest = Retained();
        var old = Retained("7000.498.2246.0");
        var vm = Model(old, newest);
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(0, vm.UnresolvedCount);
        Assert.Empty(vm.DetectedUpdates);
        Assert.Empty(vm.AutomaticUpdateQueue);
        var current = vm.VisibleApps[0];
        var older = vm.VisibleApps[1];
        Assert.Same(newest.Installed, current.Installed);
        Assert.Same(old.Installed, older.Installed);
        Assert.Equal("1.7.3", RowPresentation.InstalledVersion(current));
        Assert.Equal("1.7.2", RowPresentation.InstalledVersion(older));
        Assert.Equal("No update available", RowPresentation.Status(current, DateTimeOffset.UtcNow));
        Assert.Equal("Shared runtime", RowPresentation.Status(older, DateTimeOffset.UtcNow));
        Assert.Contains("1.7.3 (x64)", RowDetailsFormatter.NextStep(older, DateTimeOffset.UtcNow));
        Assert.Contains("7000.498.2246.0", RowDetailsFormatter.Facts(older, DateTimeOffset.UtcNow));
        Assert.False(older.Catalog.CandidatesComparable);
        Assert.Equal(VersionRelation.Unknown, current.Catalog.Relation);
        Assert.DoesNotContain("FrameworkRelease", System.Text.Json.JsonSerializer.Serialize(current));
        vm.SearchText = "1.7.2";
        Assert.Same(older, Assert.Single(vm.VisibleApps));
        vm.SearchText = "";
        vm.SetSnapshot(new([older], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        Assert.Null(Assert.Single(vm.VisibleApps).FrameworkRelease);
        Assert.Equal(1, vm.UnresolvedCount);
    }

    [Fact]
    public void AFrameworkBuildDoesNotCoverAnotherArchitectureOrAnUnverifiedTarget()
    {
        var old = Retained("7000.498.2246.0");
        var current = Retained();
        var bad = new[]
        {
            Retained(arch: "x86"), Retained("7000.1.1.0"), Retained(target: "1.7.8"),
            Retained(target: "1.7.99"), Retained(target: "1.8.3"), Retained("6000.311.13.0"),
            current with { IsStale = true },
            current with { Installed = current.Installed with { IdentityEvidenceIncomplete = true } },
            current with { Catalog = current.Catalog with { IdentityConflict = true } },
            current with { Catalog = current.Catalog with { NativeBinding = null } },
            current with { Catalog = current.Catalog with { Observations = [] } },
            current with { Catalog = current.Catalog with { Observations = [
                current.Catalog.Observations[0] with { CheckedAt = DateTimeOffset.UtcNow.AddHours(-7) }] } },
            current with { Catalog = current.Catalog with { InstalledCopy = current.Catalog.InstalledCopy! with { State = InstalledCopyState.Failed } } },
            current with { Catalog = current.Catalog with { Latest = current.Catalog.Latest! with { SourceId = "untrusted" } } }
        };
        foreach (var other in bad)
        {
            var vm = Model(old, other);
            var untouched = vm.VisibleApps.Single(r => r.Installed == old.Installed);
            Assert.Null(untouched.FrameworkRelease);
            Assert.Null(untouched.SharedRuntimeReason);
        }
        Assert.All(Model(old, current, current).VisibleApps, r => Assert.Null(r.FrameworkRelease));
        var offer = current with { Status = AppStatus.UpdateAvailable };
        Assert.All(Model(old, offer).VisibleApps, r => Assert.Null(r.FrameworkRelease));
    }

    private static InstalledApp Framework(string name, string version)
    {
        var family = name + "_8wekyb3d8bbwe";
        var full = name + "_" + version + "_x64__8wekyb3d8bbwe";
        return new("family:" + family + ":user", name, "Microsoft Corporation", version, "x64",
            "user", "", ["synthetic structured package inventory"])
        {
            PackageFamilyName = family, InstallerType = "msix",
            IdentityEvidence = [new("msix", family, name, "Microsoft Corporation", version, "user",
                PublisherIdentity: "CN=Microsoft Corporation", FullName: full, Architecture: "x64")]
        };
    }

    private static CatalogResult Observation(InstalledApp app, string version, VersionRelation relation,
        InstalledCopyState state, DateTimeOffset now)
    {
        var binding = new ProviderBinding("winget", ManifestResolver.PublicSourceId, app.Name, app.Channel,
            app.Identity, app.Scope, app.Architecture, app.ProductCode, app.PackageFamilyName)
        { InstalledVersion = app.InstalledVersion };
        var observation = new ReleaseObservation(binding, version, relation, ObservationState.Fresh,
            now, null, null, Page, "Synthetic catalog evidence");
        return new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, app.Name, version, "", "x64", "msix", null),
            relation, now, "Synthetic exact-family catalog observation")
        {
            NativeBinding = binding, Observations = [observation],
            DisplayLatest = relation == VersionRelation.Unknown ? null : observation,
            OfficialPageActions = [new(binding, Page, now, "Synthetic verified page")],
            Link = new(DownloadKind.OfficialPage, Page, "Synthetic verified page"),
            InstalledCopy = new(state, app.Identity, ManifestResolver.PublicSourceId, app.Name,
                app.InstalledVersion, app.InstalledVersion, null, "Synthetic unresolved update target")
        };
    }

    private static object Convert(AppRow row, string parameter) =>
        new RowConverter().Convert(row, typeof(object), parameter, CultureInfo.InvariantCulture);

    private static MainWindowViewModel Model(params AppRow[] rows)
    {
        var vm = new MainWindowViewModel(new RefreshCoordinator(new EmptyInventory(), new Resolver(rows[0].Catalog)))
        { UpdatesOnly = false, ShowAdditionalApps = true };
        vm.SetSnapshot(new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        return vm;
    }
    private sealed class EmptyInventory : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow));
    }
    private sealed class Resolver(CatalogResult result) : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(result);
    }
    private sealed class Catalog(InstalledApp app, string version, string? mapped = null) : IReadOnlyCatalog
    {
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([app.Name]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id,
            string architecture, CancellationToken ct) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>(
                [new(source, id, version, "", architecture, "msix", null)]);
        public VersionRelation CompareVersions(ReleaseMetadata release, string installed) =>
            NumericReleaseVersion.Compare(release.Version, installed);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken ct) =>
            Task.FromResult(release);
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult<Uri?>(Page);
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp installed, string source,
            string package, CancellationToken ct) => Task.FromResult<InstalledCopyAssessment?>(new(
                mapped is null ? InstalledCopyState.Missing : InstalledCopyState.Exact, installed.Identity,
                source, package, installed.InstalledVersion, installed.InstalledVersion, mapped, "Synthetic native mapping"));
    }
}
