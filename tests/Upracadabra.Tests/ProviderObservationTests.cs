using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class ProviderObservationTests
{
    [Fact] public void ContradictoryNativeVersionOrderCannotSelectAnActionTarget()
    {
        var releases = new ReleaseMetadata[] { new(ManifestResolver.PublicSourceId, "Fixture.App", "1.0", "", "x86", "exe", null),
            new(ManifestResolver.PublicSourceId, "Fixture.App", "2.0", "", "x86", "exe", null) };
        Assert.Null(VersionSelection.Greatest(releases, "", (candidate, other) => candidate.Version == other ? VersionRelation.Equal : VersionRelation.Greater));
    }
    private static InstalledApp App => new("exact-instance", "Firefox", "Mozilla", "140.0", "x86", "user", "", ["fixture"])
        { ProductCode = "exact-code", InstallerType = "exe" };
    private static MetadataMapping Mapping => new(ManifestResolver.PublicSourceId, "Mozilla.Firefox", "", "fixture", "vendor", "stable", new("https://www.firefox.com/"));
    [Fact] public async Task MetadataNeverReplacesNativeActionTarget()
    {
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping]).ResolveAsync(App, default);
        Assert.Equal("141.0", result.Latest?.Version); Assert.Equal("142.0", result.DisplayLatest?.Version);
        Assert.Equal("winget", result.NativeBinding?.ProviderId); Assert.Equal("fixture", result.DisplayLatest?.Binding.ProviderId);
        Assert.Null(result.Latest?.InstallerUri); Assert.Equal(2, result.Observations.Count);
    }
    [Fact] public async Task MetadataBindsOneInstalledScopeAndInstance()
    {
        var resolver = new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping]);
        var first = await resolver.ResolveAsync(App, default);
        var otherApp = App with { Identity = "other-instance", Scope = "machine", ProductCode = "other-code" };
        var other = await resolver.ResolveAsync(otherApp, default);
        Assert.True(first.DisplayLatest?.Binding.Binds(App)); Assert.False(first.DisplayLatest?.Binding.Binds(otherApp) ?? true);
        Assert.True(other.DisplayLatest?.Binding.Binds(otherApp));
    }
    [Fact] public async Task NameOnlyAndWrongSourceCannotGainMetadataEvidence()
    {
        var provider = new Provider(); var catalog = new Catalog();
        var resolver = new ProviderCatalogResolver(catalog, [provider], [Mapping]);
        Assert.Empty((await resolver.ResolveAsync(App with { ProductCode = null }, default)).Observations);
        Assert.Equal(0, catalog.IdentityCalls); Assert.Equal(0, provider.Calls);
        await new ProviderCatalogResolver(catalog, [provider], [Mapping with { NativeSourceId = "other-source" }]).ResolveAsync(App, default);
        Assert.Equal(0, provider.Calls);
    }
    [Fact] public async Task MetadataProviderFailureRetainsNativeAndIndependentUsefulObservation()
    {
        var bad = new Provider { Id = "bad", Fail = true };
        var result = await new ProviderCatalogResolver(new Catalog(), [bad, new Provider()],
            [Mapping with { ProviderId = "bad" }, Mapping]).ResolveAsync(App, default);
        Assert.Equal("141.0", result.Latest?.Version); Assert.Equal("142.0", result.DisplayLatest?.Version);
        Assert.Contains(result.Observations, o => o.Binding.ProviderId == "bad" && o.State == ObservationState.Failed);
    }
    [Fact] public async Task ProviderBudgetRetainsCompletedObservationsWhenAnotherProviderStalls()
    {
        var never = new TaskCompletionSource<ReleaseObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new Provider { Id = "stalled", Pending = never.Task };
        try
        {
            var result = await new ProviderCatalogResolver(new Catalog(), [stalled, new Provider()],
                [Mapping with { ProviderId = "stalled" }, Mapping], metadataBudget: TimeSpan.FromMilliseconds(30)).ResolveAsync(App, default).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("142.0", result.DisplayLatest?.Version);
            Assert.Contains(result.Observations, x => x.Binding.ProviderId == "stalled" && x.State == ObservationState.Failed);
        }
        finally { never.TrySetException(new IOException("late provider failure")); }
    }
    [Fact] public async Task ProvenIdentityStartsVendorWhileNativeMetadataIsStillBlocked()
    {
        var nativeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativePending = new TaskCompletionSource<IReadOnlyList<ReleaseMetadata>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vendorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new ProviderCatalogResolver(new Catalog { PendingCandidates = nativePending.Task, NativeStarted = nativeStarted },
            [new Provider { Started = vendorStarted }], [Mapping], metadataBudget: TimeSpan.FromMilliseconds(100));
        var run = resolver.ResolveAsync(App, default);
        try
        {
            await nativeStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await vendorStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
            var result = await run.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(CheckOutcome.Failed, result.Outcome); Assert.Null(result.Latest);
            Assert.True(result.NativeBinding?.Binds(App)); Assert.Equal("142.0", result.DisplayLatest?.Version);
        }
        finally { nativePending.TrySetException(new IOException("late native failure")); }
    }
    [Fact] public async Task NativeMetadataTimeoutKeepsVendorRowBeforeOuterRefreshBudget()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ReleaseMetadata>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new ProviderCatalogResolver(new Catalog { PendingCandidates = pending.Task }, [new Provider()], [Mapping], metadataBudget: TimeSpan.FromMilliseconds(40));
        try
        {
            var coordinator = new RefreshCoordinator(new Inventory(), resolver, new(OperationBudget: TimeSpan.FromMilliseconds(500)));
            var row = Assert.Single((await coordinator.RefreshAsync(default)).Rows);
            Assert.Equal(AppStatus.UpdateAvailable, row.Status); Assert.Equal(CheckOutcome.Failed, row.Catalog.Outcome);
            Assert.Equal("142.0", row.Catalog.DisplayLatest?.Version); Assert.NotNull(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow));
        }
        finally { pending.TrySetException(new IOException("late native failure")); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task OuterMetadataBudgetRetainsCompletedVendorObservationAndProvenBinding(bool totalBudget)
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ReleaseMetadata>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new ProviderCatalogResolver(new Catalog { PendingCandidates = pending.Task }, [new Provider()], [Mapping], metadataBudget: TimeSpan.FromSeconds(2));
        try
        {
            var coordinator = new RefreshCoordinator(new Inventory(), resolver, new(OperationBudget: totalBudget ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(100),
                TotalBudget: totalBudget ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(5)));
            var row = Assert.Single((await coordinator.RefreshAsync(default)).Rows);
            Assert.Equal(AppStatus.UpdateAvailable, row.Status); Assert.True(row.Catalog.NativeBinding?.Binds(App));
            Assert.Equal("142.0", row.Catalog.DisplayLatest?.Version); Assert.Equal(CheckOutcome.Failed, row.Catalog.Outcome);
        }
        finally { pending.TrySetException(new IOException("late native failure")); }
    }
    [Fact] public async Task CallerCancellationDuringNativeWorkPropagatesAndDoesNotReturnPartialAsCompleted()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<IReadOnlyList<ReleaseMetadata>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var resolver = new ProviderCatalogResolver(new Catalog { PendingCandidates = pending.Task, NativeStarted = started }, [new Provider()], [Mapping]);
        var run = resolver.ResolveAsync(App, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromMilliseconds(500)));
        }
        finally { pending.TrySetException(new IOException("late native failure")); }
    }
    [Fact] public async Task RepeatedInstancesOfOneStalledProviderCannotSuppressHealthyProvider()
    {
        var pending = new TaskCompletionSource<ReleaseObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bad = new Provider { Id = "stalled", Pending = pending.Task }; var healthy = new Provider();
        var resolver = new ProviderCatalogResolver(new Catalog(), [bad, healthy], [Mapping with { ProviderId = "stalled" }, Mapping], metadataBudget: TimeSpan.FromMilliseconds(50));
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var result = await resolver.ResolveAsync(App with { Identity = "instance-" + i, ProductCode = "code-" + i }, default);
                Assert.Equal("142.0", result.DisplayLatest?.Version);
                Assert.Contains(result.Observations, x => x.Binding.ProviderId == "stalled" && x.State == ObservationState.Failed);
            }
            Assert.Equal(1, bad.Calls); Assert.Equal(3, healthy.Calls);
        }
        finally { pending.TrySetException(new IOException("late provider failure")); }
    }
    [Fact] public async Task SourceRefreshFailureStillChecksExactCorrelatedVendor()
    {
        var resolver = new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping]);
        var coordinator = new RefreshCoordinator(new Inventory(), resolver, refreshCatalog: _ => throw new IOException("offline"));
        var snapshot = await coordinator.RefreshAsync(default); var row = Assert.Single(snapshot.Rows);
        Assert.Equal("142.0", row.Catalog.DisplayLatest?.Version); Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.Equal(CheckOutcome.Failed, row.Catalog.Outcome); Assert.False(snapshot.Complete);
    }
    [Fact] public async Task MetadataFailureMarksCoveragePartialWithoutDroppingNativeRow()
    {
        var coordinator = new RefreshCoordinator(new Inventory(), new ProviderCatalogResolver(new Catalog(), [new Provider { Fail = true }], [Mapping]));
        var snapshot = await coordinator.RefreshAsync(default);
        Assert.Equal("141.0", Assert.Single(snapshot.Rows).Catalog.DisplayLatest?.Version);
        Assert.False(snapshot.Complete); Assert.Contains(snapshot.CoverageWarnings, x => x.Contains("fixture", StringComparison.Ordinal));
    }
    [Theory] [InlineData(null, false)] [InlineData("localized 140", false)] [InlineData("140.0", true)]
    public async Task UncertainInstalledVersionsDoNotBecomeComparable(string? version, bool conflicting)
    {
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping])
            .ResolveAsync(App with { InstalledVersion = version, ConflictingVersions = conflicting }, default);
        Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation ?? VersionRelation.Unknown);
        Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(App with { InstalledVersion = version, ConflictingVersions = conflicting }, result, DateTimeOffset.UtcNow).Status);
    }
    [Fact] public async Task WrongChannelDoesNotCallStableAdapter()
    {
        var provider = new Provider();
        var result = await new ProviderCatalogResolver(new Catalog(), [provider], [Mapping]).ResolveAsync(App with { Channel = "beta" }, default);
        Assert.Equal(0, provider.Calls); Assert.Empty(result.OfficialPageActions);
    }
    [Fact] public async Task StaleMetadataCannotProduceCurrentOrPageAction()
    {
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider { Stale = true }], [Mapping]).ResolveAsync(App, default);
        Assert.DoesNotContain(result.OfficialPageActions, x => x.Binding.ProviderId == "fixture");
        Assert.Equal("141.0", result.DisplayLatest?.Version);
    }
    [Fact] public async Task FailedProviderCannotMakeEqualNativeObservationCurrent()
    {
        var app = App with { InstalledVersion = "141.0" };
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider { Fail = true }], [Mapping]).ResolveAsync(app, default);
        Assert.Equal(AppStatus.CheckFailed, AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow).Status);
        Assert.Equal("141.0", result.DisplayLatest?.Version);
    }
    [Fact] public async Task FreshVendorCannotRenewStaleNativeActionTarget()
    {
        var result = await new ProviderCatalogResolver(new Catalog { StaleSource = true }, [new Provider()], [Mapping]).ResolveAsync(App, default);
        var row = AppStatusEvaluator.Evaluate(App, result, DateTimeOffset.UtcNow);
        Assert.Equal("142.0", row.Catalog.DisplayLatest?.Version);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }
    [Fact] public async Task StaleProviderCannotMakeEqualNativeObservationCurrent()
    {
        var app = App with { InstalledVersion = "141.0" };
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider { Stale = true }], [Mapping]).ResolveAsync(app, default);
        Assert.Equal(AppStatus.NotChecked, AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow).Status);
    }
    [Fact] public async Task UnsafeProviderPageAndChangedBindingAreRejectedWithoutErasingNative()
    {
        foreach (var provider in new[] { new Provider { UnsafePage = true }, new Provider { WrongBinding = true } })
        {
            var result = await new ProviderCatalogResolver(new Catalog(), [provider], [Mapping]).ResolveAsync(App, default);
            Assert.Equal("141.0", result.DisplayLatest?.Version);
            Assert.Contains(result.Observations, o => o.Binding.ProviderId == "fixture" && o.State == ObservationState.Failed);
            Assert.Empty(result.OfficialPageActions);
        }
    }
    [Fact] public async Task NativeMetadataFailureDoesNotEraseProvenIdentityOrVendorObservation()
    {
        var result = await new ProviderCatalogResolver(new Catalog { FailCandidates = true }, [new Provider()], [Mapping]).ResolveAsync(App, default);
        Assert.Equal(CheckOutcome.Failed, result.Outcome); Assert.NotNull(result.NativeBinding); Assert.Null(result.Latest);
        Assert.Equal("142.0", result.DisplayLatest?.Version);
    }
    [Fact] public async Task AmbiguousExactIdentityCannotAuthorizeVendorMapping()
    {
        var provider = new Provider(); var result = await new ProviderCatalogResolver(new Catalog { Ambiguous = true }, [provider], [Mapping]).ResolveAsync(App, default);
        Assert.Equal(CheckOutcome.Ambiguous, result.Outcome); Assert.Equal(0, provider.Calls); Assert.Empty(result.Observations);
    }
    [Fact] public async Task AddingReviewedMappingNeedsOnlyCoreProviderRegistration()
    {
        var mapping = Mapping with { NativePackageId = "Fixture.NewProduct", PackageId = "new-product" };
        var result = await new ProviderCatalogResolver(new Catalog { PackageId = "Fixture.NewProduct" }, [new Provider()], [mapping]).ResolveAsync(App, default);
        Assert.Equal("Fixture.NewProduct", result.NativeBinding?.PackageId);
        Assert.Equal("new-product", result.DisplayLatest?.Binding.PackageId);
        Assert.Equal("142.0", result.DisplayLatest?.Version);
    }
    [Fact] public async Task ProviderPageActionChecksFreshnessInstanceAndCacheProvenance()
    {
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping]).ResolveAsync(App, default);
        var now = DateTimeOffset.UtcNow; var row = AppStatusEvaluator.Evaluate(App, result, now);
        Assert.Equal(Mapping.OfficialPage, ProviderPagePolicy.GetAction(row, now)?.Page);
        Assert.Null(ProviderPagePolicy.GetAction(row with { Installed = App with { Scope = "machine" } }, now));
        Assert.Null(ProviderPagePolicy.GetAction(row with { Installed = App with { InstalledVersion = "142.0" } }, now));
        Assert.Null(ProviderPagePolicy.GetAction(row with { IsStale = true }, now));
        Assert.Null(ProviderPagePolicy.GetAction(row, now.AddHours(7)));
    }
    [Fact] public async Task DiskCacheRetainsObservationsButClearsExecutableLinksAndPageActions()
    {
        var app = App with { InstalledVersion = "142.0" };
        var result = await new ProviderCatalogResolver(new Catalog(), [new Provider()], [Mapping]).ResolveAsync(app, default);
        var root = Path.Combine(Path.GetTempPath(), "Upracadabra-provider-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = DateTimeOffset.UtcNow; var cache = new SnapshotCache(root);
            var current = AppStatusEvaluator.Evaluate(app, result, now); Assert.Equal(AppStatus.NoNewerCatalogVersion, current.Status);
            await cache.SaveAsync(new([current], [], now, now, true), default);
            var row = Assert.Single((await cache.LoadAsync(default))!.Rows);
            Assert.Equal(2, row.Catalog.Observations.Count); Assert.Empty(row.Catalog.OfficialPageActions);
            Assert.All(row.Catalog.Observations, x => Assert.Equal(ObservationState.Stale, x.State));
            Assert.Null(row.Catalog.Latest?.InstallerUri); Assert.Null(ProviderPagePolicy.GetAction(row, now));
            Assert.Equal(AppStatus.NotChecked, row.Status);
        }
        finally
        {
            var resolved = Path.GetFullPath(root); var tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("Upracadabra-provider-cache-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe cleanup.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }
    private sealed class Inventory : IInventoryReader
    { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([App], [], DateTimeOffset.UtcNow)); }
    private sealed class Provider : IReleaseMetadataProvider
    {
        public string Id = "fixture"; public string ProviderId => Id; public bool Fail, Stale, UnsafePage, WrongBinding; public int Calls; public Task<ReleaseObservation>? Pending; public TaskCompletionSource? Started;
        public Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? version, CancellationToken ct)
        {
            Calls++; Started?.TrySetResult(); if (Pending is not null) return Pending; if (Fail) throw new IOException("offline");
            return Task.FromResult(new ReleaseObservation(WrongBinding ? binding with { Scope = "machine" } : binding, "142.0", VersionRelation.Greater,
                Stale ? ObservationState.Stale : ObservationState.Fresh, DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddYears(-1), new("https://metadata.invalid/fixed.json"), UnsafePage ? new("https://evil.invalid/installer.exe") : Mapping.OfficialPage, "fixture"));
        }
    }
    private sealed class Catalog : IReadOnlyCatalog
    {
        public int IdentityCalls; public bool FailCandidates, Ambiguous, StaleSource; public string PackageId = "Mozilla.Firefox";
        public Task<IReadOnlyList<ReleaseMetadata>>? PendingCandidates; public TaskCompletionSource? NativeStarted;
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? pfn, CancellationToken ct)
        { IdentityCalls++; return Task.FromResult<IReadOnlyList<string>>(Ambiguous ? ["Mozilla.Firefox", "Mozilla.Firefox.ESR"] : [PackageId]); }
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct)
        {
            NativeStarted?.TrySetResult();
            return PendingCandidates ?? (FailCandidates ? throw new IOException("offline") : Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, "141.0", "", arch, "exe", new("https://untrusted.invalid/installer.exe")) { SourceUpdatedAt = StaleSource ? DateTimeOffset.UtcNow.AddDays(-2) : null }]));
        }
        public VersionRelation CompareVersions(ReleaseMetadata candidate, string installed) => NumericReleaseVersion.Compare(candidate.Version, installed);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata candidate, string scope, string type, CancellationToken ct)
            => Task.FromResult(candidate with { Scope = scope });
    }
    [Fact]
    public void StaleEqualityCannotClaimCurrent()
    {
        var now = DateTimeOffset.UtcNow;
        var app = new InstalledApp("instance", "App", "Publisher", "1.0", "x86", "user", "", ["fixture"]);
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Fixture.App", "1.0", "", "x86", "exe", null),
            VersionRelation.Equal, now.AddDays(-2), "exact identity");
        Assert.Equal(AppStatus.NotChecked, AppStatusEvaluator.Evaluate(app, result, now).Status);
    }
    [Theory] [InlineData(30, false)] [InlineData(61, true)]
    public void NativeCheckTimeAllowsBoundedClockSkewRatherThanReleasePublicationTime(int secondsAhead, bool expectedStale)
    {
        var now = DateTimeOffset.UtcNow;
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Fixture.App", "1.0", "", "x86", "exe", null),
            VersionRelation.Equal, now.AddSeconds(secondsAhead), "local check timestamp");
        Assert.Equal(expectedStale, AppStatusEvaluator.IsStale(result, now));
    }
}
