using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class VCRuntimeServicingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string Owner = "{AAAAAAAA-BBBB-4CCC-8DDD-000000000101}";
    private const string Raw = "14.29.30001.0";
    private const string Current = "14.51.36001";

    [Fact]
    public async Task FailedPublisherCheckKeepsAnUnverifiedRuntimeDownloadHidden()
    {
        var app = App();
        var catalog = new DownloadCatalog(Proof(app), "14.52.37001.0") { Unavailable = true };
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        Assert.Contains("Microsoft download check failed", result.Evidence);
        Assert.Equal("14.52.37005.0", result.Latest!.Version);
        Assert.Null(result.RuntimeDownload!.Version);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, result, now);
        Assert.False(RowPresentation.HasPageAction(row, now));
        Assert.False(RowPresentation.HasNewerObservation(row, now));
    }

    [Theory]
    [InlineData("14.51.36001.0", AppStatus.NoNewerDownload)]
    [InlineData("14.50.1.0", AppStatus.NoNewerDownload)]
    [InlineData("14.52.37001.0", AppStatus.UpdateAvailable)]
    [InlineData(null, AppStatus.UnknownVersion)]
    [InlineData("15.0.0.0", AppStatus.UnknownVersion)]
    public async Task VerifiedMicrosoftFileControlsOnlyTheManualOffer(string? version, AppStatus status)
    {
        var app = App();
        var catalog = new DownloadCatalog(Proof(app), version);
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, result, now);
        Assert.Equal(status, row.Status);
        Assert.Equal("14.52.37005.0", row.Catalog.Latest!.Version);
        Assert.Equal(VersionRelation.Greater, row.Catalog.Relation);
        Assert.Equal(status == AppStatus.UpdateAvailable, RowPresentation.HasPageAction(row, now));
        Assert.Equal(status == AppStatus.UpdateAvailable, RowPresentation.HasNewerObservation(row, now));
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        if (status == AppStatus.UpdateAvailable) Assert.Equal(version, RowPresentation.AvailableVersion(row, now));
        var wrong = result with { RuntimeDownload = result.RuntimeDownload! with { Architecture = "x86" } };
        Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(app, wrong, now).Status);
        var stale = result with { RuntimeDownload = result.RuntimeDownload! with { CheckedAt = now.AddHours(-7) } };
        Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(app, stale, now).Status);
        Assert.DoesNotContain("RuntimeDownload", System.Text.Json.JsonSerializer.Serialize(row));
    }

    [Theory]
    [InlineData("exe", true)]
    [InlineData("unknown", false)]
    public async Task NativeAvailabilityAloneCannotAdvertiseAnOlderMicrosoftDownload(string installer, bool canReview)
    {
        var app = App() with { InstallerType = installer };
        const string target = "14.52.37005.0";
        var catalog = new DownloadCatalog(Proof(app), Raw)
        {
            ServicingRead = _ => Task.FromResult<InstalledServicingAssessment?>(null),
            CopyRead = (installed, _, _, _) => Task.FromResult<InstalledCopyAssessment?>(
                NativeScanFixture.Copy(installed, Release("x64", target)))
        };
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, result, now);
        Assert.True(result.InstalledCopy!.UpdateAssessment!.CanOffer(app, result.InstalledCopy, result.Latest!, now));
        Assert.Equal(canReview, AppUpdateEligibility.CanReview(row, now));
        Assert.False(RowPresentation.HasPageAction(row, now));
        Assert.Equal(canReview ? AppStatus.UpdateAvailable : AppStatus.NoNewerDownload, row.Status);
        if (canReview)
        {
            Assert.Equal(target, RowPresentation.AvailableVersion(row, now));
            Assert.Null(result.RuntimeDownload!.Version);
            var lost = result with { InstalledCopy = result.InstalledCopy with { UpdateAssessment = null } };
            Assert.False(RowPresentation.HasPageAction(AppStatusEvaluator.Evaluate(app, lost, now), now));
        }
    }

    private sealed class DownloadCatalog(InstalledServicingAssessment proof, string? version)
        : Catalog(proof, "14.52.37005.0"), IRuntimeDownloadSource
    {
        public bool Unavailable { get; init; }
        public Task<RuntimeDownload> ReadRuntimeDownloadAsync(string architecture, CancellationToken token)
            => Unavailable ? throw new TimeoutException() : Task.FromResult(new RuntimeDownload(architecture, version, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("same", 1)]
    [InlineData("automatic", 1)]
    [InlineData("other-architecture", 2)]
    [InlineData("different-offer", 2)]
    [InlineData("different-map", 2)]
    [InlineData("missing-proof", 2)]
    [InlineData("missing-link", 2)]
    [InlineData("split-components", 2)]
    public void OnlyDuplicateSharedRuntimeActionsAreConsolidated(string scenario, int count)
    {
        var now = DateTimeOffset.UtcNow;
        var legacy = App("x86");
        var proof = Proof(legacy, "x86");
        var currentCode = Guid.NewGuid().ToString("B");
        var current = legacy with { Identity = "product:" + currentCode + ":machine", ProductCode = currentCode,
            InstalledVersion = Current + ".0", Name = "Microsoft Visual C++ v14 Redistributable", IdentityEvidence = [] };
        const string target = "14.52.37005.0";
        var release = Release("x86", target);
        var other = Release(scenario == "other-architecture" ? "x64" : "x86", scenario == "different-offer" ? "14.52.37004.0" : target);
        var page = new DownloadLink(DownloadKind.OfficialPage,
            new("https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist"), "Microsoft");
        var old = new AppRow(legacy, new(MatchConfidence.High, CheckOutcome.Success, release, VersionRelation.Greater, now, "legacy")
        {
            Servicing = scenario switch {
                "missing-proof" => null,
                "split-components" => proof with { Components = [proof.Components[0], Component("Additional", "14.51.36002", "x86")] },
                _ => proof },
            InstalledCopy = new(InstalledCopyState.DifferentCopy, legacy.Identity, release.SourceId, release.PackageId, Raw, Raw,
                scenario == "different-map" ? "14.50.1.0" : current.InstalledVersion, "shared"),
            Link = page
        }, AppStatus.UpdateAvailable, false);
        var active = new AppRow(current, new(MatchConfidence.High, CheckOutcome.Success, other, VersionRelation.Greater, now, "active")
        {
            InstalledCopy = new(InstalledCopyState.Exact, current.Identity, other.SourceId, other.PackageId, current.InstalledVersion,
                current.InstalledVersion, current.InstalledVersion, "exact"),
            Link = scenario == "missing-link" ? new(DownloadKind.Unavailable, null, "unverified") : page
        }, AppStatus.UpdateAvailable, false);
        if (scenario == "automatic") active = NativeScanFixture.Available(active);
        var vm = new MainWindowViewModel(new(new EmptyInventory(), new Resolver(old.Catalog)));
        try
        {
            vm.SetSnapshot(new([old, active], [], now, now, true));
            Assert.Equal(count, vm.UpdateCount);
            Assert.Equal(count, vm.DetectedUpdates.Count);
            Assert.Equal(count, vm.VisibleApps.Count);
            Assert.Equal(scenario == "automatic" ? 1 : 0, vm.AutomaticUpdateCount);
            if (count == 1)
            {
                Assert.Equal(current, Assert.Single(vm.VisibleApps).Installed);
                Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(old), out _));
                vm.UpdatesOnly = false;
                Assert.Single(vm.VisibleApps);
                vm.ShowAdditionalApps = true;
                Assert.Equal(2, vm.VisibleApps.Count);
                var shared = Assert.Single(vm.VisibleApps, r => r.Installed == legacy);
                Assert.Equal("Shared runtime", RowPresentation.Status(shared, now));
                Assert.False(AppUpdateEligibility.CanReview(shared, now));
                Assert.Contains("no separate download", RowDetailsFormatter.Summary(shared, now));
                vm.SetSnapshot(new([shared], [], now, now, true));
                Assert.Equal(1, vm.UpdateCount);
                Assert.Equal(Current, RowPresentation.InstalledVersion(Assert.Single(vm.VisibleApps)));
            }
        }
        finally { vm.StopDependencyChecks(); }
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("x86")]
    public async Task OwnedCurrentComponentsRemoveBogusOldBundleUpdate(string architecture)
    {
        var app = App(architecture); var proof = Proof(app, architecture);
        var result = await new ProviderCatalogResolver(new Catalog(proof), [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal(VersionRelation.Equal, result.Relation);
        Assert.NotNull(result.Servicing);
        Assert.Equal(Raw, app.InstalledVersion);
        Assert.Equal(InstalledCopyState.DifferentCopy, result.InstalledCopy!.State);
        Assert.False(RowPresentation.HasNewerObservation(row));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        Assert.Equal("No update available", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        var details = RowDetailsFormatter.Format(row);
        Assert.StartsWith("A newer Visual C++ runtime is already installed for this entry.", details);
        Assert.Contains(Raw, details); Assert.Contains(Current, details);
        Assert.Contains("Microsoft.VS.VC_RuntimeMinimumVSU_", details);
        Assert.Contains("machine", details);
        var vm = new MainWindowViewModel(new RefreshCoordinator(new EmptyInventory(), new Resolver(result))) { UpdatesOnly = false };
        vm.SetSnapshot(new([row], [], Now, Now, true));
        Assert.Single(vm.VisibleApps); Assert.Equal(0, vm.UpdateCount);
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _));
        vm.UpdatesOnly = true; Assert.Empty(vm.VisibleApps); vm.StopDependencyChecks();
    }

    [Fact]
    public async Task CatalogBeyondLowestOwnedComponentRemainsARealManualUpdate()
    {
        var app = App(); var proof = Proof(app) with { Components = [Component("Minimum", "14.50.1"), Component("Additional", Current)] };
        var result = await new ProviderCatalogResolver(new Catalog(proof), [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal(VersionRelation.Greater, result.Relation);
        Assert.True(RowPresentation.HasNewerObservation(row));
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("same-product")]
    [InlineData("owner-absent")]
    [InlineData("old-component")]
    [InlineData("other-architecture")]
    [InlineData("other-family")]
    [InlineData("advertised")]
    [InlineData("user-context")]
    [InlineData("provider-version")]
    [InlineData("publisher")]
    [InlineData("debug-component")]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("fingerprint")]
    [InlineData("owner")]
    [InlineData("upgrade-family")]
    [InlineData("null-component")]
    [InlineData("null-provider")]
    public async Task IncompleteOrUnrelatedEvidenceCannotSuppressAnUpdate(string fault)
    {
        var app = App(); var proof = Proof(app); var component = proof.Components[0];
        proof = fault switch
        {
            "missing" => proof with { Components = [component] },
            "duplicate" => proof with { Components = [component, component] },
            "same-product" => proof with { Components = [component, proof.Components[1] with { ProductCode = component.ProductCode }] },
            "owner-absent" => proof with { Components = [component with { OwnerRegistered = false }, proof.Components[1]] },
            "old-component" => proof with { Components = [Component("Minimum", Raw), proof.Components[1]] },
            "other-architecture" => proof with { Components = [Component("Minimum", Current, "x86"), proof.Components[1]] },
            "other-family" => proof with { Components = [Component("Minimum", "12.0.40664"), proof.Components[1]] },
            "advertised" => proof with { Components = [component with { ProductState = 1 }, proof.Components[1]] },
            "user-context" => proof with { Components = [component with { Scope = "user" }, proof.Components[1]] },
            "provider-version" => proof with { Components = [component with { ProviderVersion = "14.50.0" }, proof.Components[1]] },
            "publisher" => proof with { Components = [component with { Publisher = "Another vendor" }, proof.Components[1]] },
            "debug-component" => proof with { Components = [component with { Name = "Microsoft Visual C++ 2022 X64 Debug Runtime - " + Current }, proof.Components[1]] },
            "stale" => proof with { ObservedAt = Now.AddHours(-7) },
            "future" => proof with { ObservedAt = Now.AddMinutes(2) },
            "fingerprint" => proof with { InstalledFingerprint = "another snapshot" },
            "owner" => proof with { OwnerProductCode = Guid.Empty.ToString("B") },
            "upgrade-family" => proof with { OwnerUpgradeCode = Guid.Empty.ToString("B") },
            "null-component" => proof with { Components = [null!, proof.Components[1]] },
            "null-provider" => proof with { Components = [component with { Provider = null! }, proof.Components[1]] },
            _ => throw new InvalidOperationException()
        };
        Assert.Null(VCRuntimeServicingPolicy.ComparisonVersion(app, Release(), proof, Now));
        var result = await new ProviderCatalogResolver(new Catalog(proof), [], []).ResolveAsync(app, default);
        Assert.Null(result.Servicing);
        Assert.Equal(VersionRelation.Greater, result.Relation);
    }

    [Fact]
    public void ServicingCannotCrossRegistrationArchitectureChannelOrGeneration()
    {
        var app = App(); var proof = Proof(app);
        foreach (var changed in new[] { app with { Scope = "user" }, app with { Architecture = "x86" },
            app with { ProductCode = Guid.Empty.ToString("B") }, app with { InstalledVersion = "14.29.30003.0" },
            app with { Channel = "beta" }, app with { PackageFamilyName = "Microsoft.VCLibs.140.00_8wekyb3d8bbwe" } })
            Assert.Null(VCRuntimeServicingPolicy.ComparisonVersion(changed, Release(), proof, Now));
        Assert.Null(VCRuntimeServicingPolicy.ComparisonVersion(app, Release() with { PackageId = "Microsoft.VCRedist.2013.x64" }, proof, Now));
        Assert.Null(VCRuntimeServicingPolicy.ComparisonVersion(app, Release() with { Version = "15.0.0" }, proof, Now));
    }

    [Fact]
    public async Task ExpiredOrChangedServicingCannotRetainAnAdjustedFreshClaim()
    {
        var app = App(); var result = await new ProviderCatalogResolver(new Catalog(Proof(app)), [], []).ResolveAsync(app, default);
        Assert.NotNull(result.Servicing);
        var expired = AppStatusEvaluator.Evaluate(app, result with { Servicing = result.Servicing! with { ObservedAt = Now.AddHours(-7) } }, Now);
        Assert.True(expired.IsStale);
        Assert.NotEqual(AppStatus.UpdateAvailable, expired.Status);
        Assert.False(RowPresentation.HasPageAction(expired, Now));
        var changed = AppStatusEvaluator.Evaluate(app with { Name = "Changed registration" }, result, Now);
        Assert.True(changed.IsStale);
    }

    [Fact]
    public async Task ServicingProofCannotGrantNativeExecutionEvenWithAffirmativeNativeAvailability()
    {
        var app = App(); var result = await new ProviderCatalogResolver(new Catalog(Proof(app), "14.52.0"), [], []).ResolveAsync(app, default);
        var row = NativeScanFixture.Available(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task OptionalServicingFailureRetainsCatalogWithoutAnUnprovenUpdate()
    {
        var app = App(); var catalog = new Catalog(Proof(app)) { ServicingRead = _ => throw new IOException("Inert unavailable MSI metadata") };
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        Assert.NotNull(result.Latest); Assert.Equal(Current + ".0", result.Latest.Version);
        Assert.Equal(VersionRelation.Unknown, result.Relation); Assert.False(result.CandidatesComparable);
        Assert.False(RowPresentation.HasPageAction(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task ServicingReadBudgetRetainsObservedMetadataWithoutOfferingRawBundleUpdate()
    {
        var app = App(); var pending = new TaskCompletionSource<InstalledServicingAssessment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new Catalog(Proof(app)) { ServicingRead = _ => pending.Task };
        try
        {
            var result = await new ProviderCatalogResolver(catalog, [], [], metadataBudget: TimeSpan.FromMilliseconds(250)).ResolveAsync(app, default);
            Assert.NotNull(result.Latest); Assert.Equal(Current + ".0", result.Latest.Version);
            Assert.Equal(VersionRelation.Unknown, result.Relation);
            Assert.False(RowPresentation.HasPageAction(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
        }
        finally { pending.TrySetResult(null); }
    }

    [Fact]
    public async Task CallerCancellationPropagatesFromServicingRead()
    {
        var app = App();
        var catalog = new Catalog(Proof(app)) { ServicingRead = async ct => { await Task.Delay(Timeout.Infinite, ct); return null; } };
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, cancel.Token));
    }

    [Fact]
    public async Task ServicingCacheRoundTripRetainsProofButNeverReplaysActionability()
    {
        var app = App(); var result = await new ProviderCatalogResolver(new Catalog(Proof(app)), [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        var directory = Path.Combine(Path.GetTempPath(), "Upracadabra-vc-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new SnapshotCache(directory);
            await cache.SaveAsync(new([row], [], Now, Now, true), default);
            var loaded = Assert.Single((await cache.LoadAsync(default))!.Rows);
            Assert.True(loaded.IsStale); Assert.NotNull(loaded.Catalog.Servicing);
            Assert.Equal(2, loaded.Catalog.Servicing.Components.Count);
            Assert.False(RowPresentation.HasPageAction(loaded, DateTimeOffset.UtcNow));
            Assert.False(RowPresentation.HasVisibleAvailableVersion(loaded));
            var malformed = loaded.Catalog with { Servicing = loaded.Catalog.Servicing with { Components = [null!, null!] } };
            Assert.True(AppStatusEvaluator.Evaluate(app, malformed, DateTimeOffset.UtcNow).IsStale);
        }
        finally
        {
            // Delete only the exact file created above, then its now-empty directory.
            File.Delete(Path.Combine(directory, "snapshot.json"));
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    [Fact]
    public void ComponentWitnessCollectionIsFrozenAndNullInputIsUnproven()
    {
        var app = App(); var components = new[] { Component("Minimum", Current), Component("Additional", Current) };
        var proof = Proof(app) with { Components = components };
        components[0] = components[0] with { OwnerRegistered = false };
        Assert.NotNull(VCRuntimeServicingPolicy.ComparisonVersion(app, Release(), proof, Now));
        Assert.Null(VCRuntimeServicingPolicy.ComparisonVersion(app, Release(), proof with { Components = null! }, Now));
    }

    [Fact]
    public async Task CandidateEqualToLowerOwnedComponentDoesNotOfferAnUpdate()
    {
        var app = App(); var proof = Proof(app) with { Components = [Component("Minimum", "14.50.1"), Component("Additional", Current)] };
        var result = await new ProviderCatalogResolver(new Catalog(proof, "14.50.1.0"), [], []).ResolveAsync(app, default);
        Assert.Equal(VersionRelation.Equal, result.Relation);
        Assert.False(RowPresentation.HasPageAction(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
    }
    [Theory]
    [InlineData(null, "14.51.36001.0")]
    [InlineData(InstalledCopyState.Exact, "14.51.36001.0")]
    [InlineData(InstalledCopyState.DifferentCopy, "14.51.36001.0")]
    [InlineData(InstalledCopyState.Failed, "14.51.36001.0")]
    [InlineData(null, "14.50.0")]
    [InlineData(InstalledCopyState.Exact, "14.50.0")]
    [InlineData(InstalledCopyState.DifferentCopy, "14.50.0")]
    [InlineData(InstalledCopyState.Failed, "14.50.0")]
    public async Task VerifiedServicingControlsNonUpdatePresentationRegardlessOfNativeCopyAssessment(InstalledCopyState? state, string target)
    {
        var app = App(); var catalog = new Catalog(Proof(app), target)
        {
            CopyRead = (installed, source, id, _) => Task.FromResult<InstalledCopyAssessment?>(state is null ? null
                : new(state.Value, installed.Identity, source, id, Raw, Raw, Current, "Inert native targeting result"))
        };
        var result = await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Contains(result.Relation, new[] { VersionRelation.Equal, VersionRelation.Less });
        Assert.Equal("No update available", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        Assert.False(CatalogStatusPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        Assert.StartsWith("A newer Visual C++ runtime is already installed for this entry.", RowDetailsFormatter.Format(row));
    }

    [Fact]
    public async Task ValidServicingSurvivesNativeCopyBudgetExpiryWithoutUserMatchingRequest()
    {
        var app = App(); var pending = new TaskCompletionSource<InstalledCopyAssessment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new Catalog(Proof(app)) { CopyRead = (_, _, _, _) => pending.Task };
        try
        {
            var result = await new ProviderCatalogResolver(catalog, [], [], metadataBudget: TimeSpan.FromMilliseconds(250)).ResolveAsync(app, default);
            var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
            Assert.NotNull(result.Servicing); Assert.Equal(VersionRelation.Equal, result.Relation);
            Assert.Equal("No update available", RowPresentation.Status(row, DateTimeOffset.UtcNow));
            Assert.StartsWith("A newer Visual C++ runtime is already installed for this entry.", RowDetailsFormatter.Format(row));
        }
        finally { pending.TrySetResult(null); }
    }

    [Fact]
    public async Task DirectPresentationCannotUseExpiredAdjustedComparisonBeforeVmReevaluation()
    {
        var app = App(); var result = await new ProviderCatalogResolver(new Catalog(Proof(app), "14.52.0"), [], []).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        var expired = row with { Catalog = row.Catalog with { Servicing = row.Catalog.Servicing! with { ObservedAt = Now.AddHours(-7) } } };
        Assert.False(RowPresentation.HasNewerObservation(expired, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(expired, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasPageAction(expired, DateTimeOffset.UtcNow));
    }
    internal static InstalledApp App(string arch = "x64") => new("product:" + Owner + ":machine",
        "Microsoft Visual C++ 2015-2019 Redistributable (" + arch + ") - 14.29.30001", "Microsoft Corporation",
        Raw, null, "machine", "", ["WinGet installed catalog", "Uninstall registry"])
    {
        ProductCode = Owner, InstallerType = "exe",
        IdentityEvidence = [new("registry", Owner, "Microsoft Visual C++ 2015-2019 Redistributable (" + arch + ") - 14.29.30001",
            "Microsoft Corporation", Raw, "machine", "32")]
    };
    internal static ReleaseMetadata Release(string arch = "x64", string version = Current + ".0") =>
        new(ManifestResolver.PublicSourceId, "Microsoft.VCRedist.2015+." + arch, version, "", "unknown", "exe", null);
    internal static InstalledServicingAssessment Proof(InstalledApp app, string arch = "x64") => new(
        VCRuntimeServicingPolicy.RuleId, UpdatePlanningRequest.Fingerprint(app), ManifestResolver.PublicSourceId,
        "Microsoft.VCRedist.2015+." + arch, Owner,
        arch == "x64" ? "VC,redist.x64,amd64,14.29,bundle" : "VC,redist.x86,x86,14.29,bundle", Raw,
        arch == "x64" ? "{C146EF48-4D31-3C3D-A2C5-1E91AF8A0A9B}" : "{F899BAD3-98ED-308E-A905-56B5338963FF}", arch, Now)
        { Components = [Component("Minimum", Current, arch), Component("Additional", Current, arch)] };
    private static InstalledServicingComponent Component(string role, string version, string arch = "x64") => new(
        "Microsoft.VS.VC_Runtime" + role + "VSU_" + (arch == "x64" ? "amd64" : "x86") + ",v14",
        role == "Minimum" ? "{931A2CF0-2404-45EA-82F5-345735AE6A90}" : "{6FA797CF-6B76-4B6D-87EE-768F92008720}",
        version, version, "Microsoft Visual C++ 2022 " + arch.ToUpperInvariant() + " " + role + " Runtime - " + version,
        "Microsoft Corporation", "machine", 5, true);
    private class Catalog(InstalledServicingAssessment proof, string version = Current + ".0") : IReadOnlyCatalog
    {
        public Func<CancellationToken, Task<InstalledServicingAssessment?>>? ServicingRead { get; init; }
        public Func<InstalledApp, string, string, CancellationToken, Task<InstalledCopyAssessment?>>? CopyRead { get; init; }
        public Task<InstalledServicingAssessment?> AssessServicingAsync(InstalledApp app, string source, string id, CancellationToken ct) => ServicingRead?.Invoke(ct) ?? Task.FromResult<InstalledServicingAssessment?>(proof);
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([proof.PackageId]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>([Release(proof.Architecture, version)]);
        public VersionRelation CompareVersions(ReleaseMetadata release, string installed) => NumericReleaseVersion.Compare(release.Version, installed);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken ct) => Task.FromResult(release);
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult<Uri?>(new("https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist"));
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string source, string id, CancellationToken ct) => CopyRead?.Invoke(app, source, id, ct) ?? Task.FromResult<InstalledCopyAssessment?>(new(InstalledCopyState.DifferentCopy, app.Identity, source, id, app.InstalledVersion, app.InstalledVersion, Current, "Another catalog copy is installed."));
    }
    private sealed class EmptyInventory : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([], [], Now)); }
    private sealed class Resolver(CatalogResult result) : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(result); }
}
