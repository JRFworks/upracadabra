using System.Net;
using System.Text;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class Task11ObservationTests
{
    private static InstalledApp App(string version = "2.0.30") => new("fixture-copy", "Fixture app", "Fixture publisher", version, "x64", "machine", "", ["Synthetic exact registration"])
        { ProductCode = "fixture-code", InstallerType = "exe" };
    private static ProviderBinding Binding(InstalledApp app, string provider = "winget") => new(provider, ManifestResolver.PublicSourceId, "Fixture.App", app.Channel,
        app.Identity, app.Scope, app.Architecture, app.ProductCode, app.PackageFamilyName) { InstalledVersion = app.InstalledVersion };
    private static ReleaseObservation Observation(InstalledApp app, DateTimeOffset now, VersionRelation relation, string provider = "winget") =>
        new(Binding(app, provider), "2.0.30", relation, ObservationState.Fresh, now, null, null, Page, "Synthetic exact observation");
    private static readonly Uri Page = new("https://example.test/download/");
    private static readonly MetadataMapping Mapping = new(ManifestResolver.PublicSourceId, "Fixture.App", "", "github-releases", "github.com", "keepassxreboot/keepassxc", new("https://keepassxc.org/download/"));

    [Theory]
    [InlineData("status")]
    [InlineData("page")]
    public async Task ExpiredCachedGreaterCannotBorrowFreshNativeEqualAtPointOfUse(string contract)
    {
        var clock = new Clock { Now = DateTimeOffset.UtcNow.AddHours(-6).AddMinutes(1) };
        using var client = new BoundedMetadataClient(new Handler("2.0.31"), clock);
        var provider = new GitHubReleaseProvider(client);
        await provider.ObserveAsync(Binding(App()) with { ProviderId = Mapping.ProviderId, SourceId = Mapping.SourceId, PackageId = Mapping.PackageId }, "2.0.30", default);
        clock.Now = DateTimeOffset.UtcNow.AddSeconds(1);
        var resolver = new ProviderCatalogResolver(new Catalog(clock), [provider], [Mapping], clock);
        var result = await resolver.ResolveAsync(App(), default);
        clock.Now = DateTimeOffset.UtcNow.AddSeconds(1);
        var row = AppStatusEvaluator.Evaluate(App(), result, clock.Now);
        Assert.Equal(ObservationState.Cached, row.Catalog.DisplayLatest!.State);
        Assert.Equal("Newer release", RowPresentation.Status(row, clock.Now));
        Assert.True(RowPresentation.HasPageAction(row, clock.Now));
        var vm = Vm(clock, row); vm.UpdatesOnly = true; Assert.Single(vm.VisibleApps);
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.True(ProviderPagePolicy.GetAction(row, clock.Now) is { Binding.ProviderId: "winget" });
        if (contract == "status") Assert.NotEqual("Newer release", RowPresentation.Status(row, clock.Now));
        else Assert.False(RowPresentation.HasPageAction(row, clock.Now));
        Assert.Equal("2.0.31", row.Catalog.DisplayLatest.Version); // Historical provenance is retained.
        Assert.False(RowPresentation.HasNewerObservation(row, clock.Now));
        Assert.Equal("2.0.30", RowPresentation.AvailableVersion(row, clock.Now));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row, clock.Now));
        Assert.Contains("Historical observation: 2.0.31", RowPresentation.VersionTip(row, clock.Now));
        Assert.Equal(0, vm.UpdateCount); Assert.Empty(vm.DetectedUpdates); Assert.Empty(vm.VisibleApps);
        vm.UpdatesOnly = false; vm.ReevaluateFreshness();
        Assert.Equal(0, vm.UpdateCount);
        Assert.False(RowPresentation.HasPageAction(Assert.Single(vm.VisibleApps), clock.Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OldGreaterBindingCannotProjectCurrentUpdateForChangedInstalledVersion(bool includeCurrentEqual)
    {
        var clock = new Clock(); var app = App(); var oldApp = App("2.0.26");
        var old = Observation(oldApp, clock.Now, VersionRelation.Greater);
        var equal = Observation(app, clock.Now, VersionRelation.Equal);
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, Release(clock.Now), VersionRelation.Greater, clock.Now, "Old relation retained for defensive evaluator input")
        { NativeBinding = old.Binding, DisplayLatest = old, Observations = includeCurrentEqual ? [old, equal] : [old],
            OfficialPageActions = [new(old.Binding, Page, old.CheckedAt, old.Evidence), new(equal.Binding, Page, equal.CheckedAt, equal.Evidence)] };
        var row = AppStatusEvaluator.Evaluate(app, result, clock.Now);
        Assert.Equal(includeCurrentEqual ? AppStatus.NoNewerCatalogVersion : AppStatus.NotChecked, row.Status);
        Assert.Equal(!includeCurrentEqual, row.IsStale);
        Assert.False(AppUpdateEligibility.CanReview(row, clock.Now));
        var vm = Vm(clock, row); Assert.Equal(0, vm.UpdateCount);
        vm.UpdatesOnly = true; Assert.Empty(vm.VisibleApps);
        Assert.False(RowPresentation.HasPageAction(row, clock.Now));
        Assert.Equal(includeCurrentEqual, ProviderPagePolicy.GetAction(row, clock.Now) is not null);
        Assert.Equal("2.0.26", row.Catalog.Observations[0].Binding.InstalledVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameResolverAndPayloadCacheRebindChangedInventoryAndNeverRenewStaleBytes(bool failSources)
    {
        var clock = new Clock { Now = DateTimeOffset.UtcNow.AddSeconds(1) };
        var handler = new Handler("2.0.30"); using var client = new BoundedMetadataClient(handler, clock);
        var resolver = new ProviderCatalogResolver(new Catalog(clock), [new GitHubReleaseProvider(client)], [Mapping], clock);
        var inventory = new Inventory(App("2.0.26")); var sourceFailed = false;
        var coordinator = new RefreshCoordinator(inventory, resolver, timeProvider: clock,
            refreshCatalog: _ => sourceFailed ? Task.FromException(new IOException("Synthetic offline source")) : Task.CompletedTask);
        var before = Assert.Single((await coordinator.RefreshAsync(default)).Rows);
        var old = Assert.Single(before.Catalog.Observations, x => x.Binding.ProviderId == Mapping.ProviderId);
        Assert.Equal(VersionRelation.Greater, old.Relation); Assert.Equal("2.0.26", old.Binding.InstalledVersion);
        Assert.True(RowPresentation.HasNewerObservation(before, clock.Now));
        inventory.Current = App(); clock.Now += TimeSpan.FromMinutes(5);
        if (failSources) { clock.Now += TimeSpan.FromHours(7); sourceFailed = true; handler.Status = HttpStatusCode.ServiceUnavailable; }
        var after = Assert.Single((await coordinator.RefreshAsync(default)).Rows);
        var current = Assert.Single(after.Catalog.Observations, x => x.Binding.ProviderId == Mapping.ProviderId);
        Assert.Equal("2.0.30", current.Version); Assert.Equal("2.0.30", current.Binding.InstalledVersion);
        Assert.True(current.Binding.Binds(inventory.Current)); Assert.False(old.Binding.Binds(inventory.Current));
        Assert.Equal(VersionRelation.Equal, current.Relation); Assert.Equal(old.CheckedAt, current.CheckedAt);
        Assert.Equal(failSources ? ObservationState.Stale : ObservationState.Cached, current.State);
        Assert.Equal(failSources ? 2 : 1, handler.Calls);
        Assert.False(AppUpdateEligibility.CanReview(after, clock.Now)); Assert.False(RowPresentation.HasNewerObservation(after, clock.Now));
        Assert.NotEqual("Newer release", RowPresentation.Status(after, clock.Now));
        var vm = Vm(clock, after); Assert.Equal(0, vm.UpdateCount); vm.UpdatesOnly = true; Assert.Empty(vm.VisibleApps);
        Assert.False(RowPresentation.HasPageAction(after, clock.Now));
        if (failSources) { Assert.True(after.IsStale); Assert.Null(ProviderPagePolicy.GetAction(after, clock.Now)); Assert.Null(after.Catalog.DisplayLatest); }
        else { Assert.False(after.IsStale); Assert.Equal(AppStatus.NoNewerCatalogVersion, after.Status); Assert.Equal(VersionRelation.Equal, after.Catalog.Relation); }
    }

    [Fact]
    public void UnknownChannelIndependentReferenceKeepsItsLabelAndExpiresAtPointOfUse()
    {
        var clock = new Clock(); var app = App() with { Channel = null };
        var binding = Binding(app, "fixture-reference") with { IndependentIdentity = true, InstalledName = app.Name, InstalledPublisher = app.Publisher, ComparisonSupported = false };
        var observation = Observation(app, clock.Now, VersionRelation.Unknown) with { Binding = binding };
        var result = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, clock.Now, "Independent reference")
            { Observations = [observation], DisplayLatest = observation, OfficialPageActions = [new(binding, Page, clock.Now, observation.Evidence)] };
        var row = AppStatusEvaluator.Evaluate(app, result, clock.Now);
        Assert.True(RowPresentation.IsIndependentReference(row, clock.Now)); Assert.False(RowPresentation.HasNewerObservation(row, clock.Now));
        Assert.Equal("Stable reference page", RowPresentation.PageActionLabel(row)); Assert.Contains("channel unknown", RowPresentation.ComparisonLimit(row));
        Assert.Equal("2.0.30", RowPresentation.AvailableVersion(row, clock.Now)); Assert.True(RowPresentation.HasPageAction(row, clock.Now));
        Assert.Equal(Page, RowPresentation.GetPageAction(row, clock.Now)!.Page);
        clock.Now += TimeSpan.FromHours(7);
        Assert.False(RowPresentation.IsIndependentReference(row, clock.Now)); Assert.False(RowPresentation.HasPageAction(row, clock.Now));
        Assert.Equal("Unknown", RowPresentation.AvailableVersion(row, clock.Now)); Assert.False(RowPresentation.HasVisibleAvailableVersion(row, clock.Now));
        Assert.Single(row.Catalog.Observations);
    }

    [Fact]
    public void UpdatePageUsesGreaterObservationRatherThanAnUnrelatedEqualProductPage()
    {
        var clock = new Clock(); var app = App("2.0.26");
        var equal = Observation(app, clock.Now, VersionRelation.Equal);
        var greater = Observation(app, clock.Now, VersionRelation.Greater, "fixture-vendor") with { OfficialPage = Mapping.OfficialPage };
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, Release(clock.Now), VersionRelation.Equal, clock.Now, "Separate product and release evidence")
            { NativeBinding = equal.Binding, Observations = [equal, greater], DisplayLatest = greater,
              OfficialPageActions = [new(equal.Binding, Page, clock.Now, equal.Evidence), new(greater.Binding, Mapping.OfficialPage, clock.Now, greater.Evidence)] };
        var row = AppStatusEvaluator.Evaluate(app, result, clock.Now);
        Assert.Equal(Page, ProviderPagePolicy.GetAction(row, clock.Now)!.Page);
        Assert.Equal(Mapping.OfficialPage, RowPresentation.GetPageAction(row, clock.Now)!.Page);
        var vm = Vm(clock, row); Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out var page)); Assert.Equal(Mapping.OfficialPage, page);
    }

    [Fact]
    public void LegacyResultWithoutObservationMetadataKeepsIntentionalRelationProjection()
    {
        var clock = new Clock(); var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, Release(clock.Now), VersionRelation.Greater, clock.Now, "Legacy catalog result");
        var row = AppStatusEvaluator.Evaluate(App("2.0.26"), result, clock.Now);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status); Assert.False(row.IsStale);
        Assert.Equal("Newer release", RowPresentation.Status(row, clock.Now)); Assert.Equal(1, Vm(clock, row).UpdateCount);
        Assert.False(AppUpdateEligibility.CanReview(row, clock.Now));
    }

    [Fact]
    public void UnboundNativeBindingWithoutObservationsCannotUseLegacyGreaterFallback()
    {
        var clock = new Clock(); var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, Release(clock.Now), VersionRelation.Greater, clock.Now, "Changed snapshot") { NativeBinding = Binding(App("2.0.26")) };
        var row = AppStatusEvaluator.Evaluate(App(), result, clock.Now);
        Assert.True(row.IsStale); Assert.Equal(AppStatus.NotChecked, row.Status); Assert.Equal(0, Vm(clock, row).UpdateCount);
        Assert.Equal("Unknown", RowPresentation.AvailableVersion(row, clock.Now));
    }
    [Fact]
    public void StillValidExactNativeAssessmentKeepsItsStatusWhenDisplayObservationExpires()
    {
        var clock = new Clock(); var app = App("2.0.26"); var native = Observation(app, clock.Now, VersionRelation.Greater);
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, Release(clock.Now), VersionRelation.Greater, clock.Now, "Exact native snapshot")
            { NativeBinding = native.Binding, Observations = [native], DisplayLatest = native };
        var row = NativeScanFixture.Available(AppStatusEvaluator.Evaluate(app, result, clock.Now));
        clock.Now += TimeSpan.FromHours(7);
        Assert.False(native.IsFresh(clock.Now)); Assert.True(AppUpdateEligibility.CanReview(row, clock.Now));
        Assert.Equal("Update", RowPresentation.Status(row, clock.Now));
        Assert.Equal("2.0.30", RowPresentation.AvailableVersion(row, clock.Now)); Assert.True(RowPresentation.HasNewerObservation(row, clock.Now));
        Assert.False(RowPresentation.HasPageAction(row, clock.Now));
    }
    private static MainWindowViewModel Vm(Clock clock, AppRow row)
    {
        var vm = new MainWindowViewModel(new(new Inventory(row.Installed), new NoResolver()), timeProvider: clock) { UpdatesOnly = false };
        vm.SetSnapshot(new([row], [], clock.Now, clock.Now, true)); return vm;
    }
    private static ReleaseMetadata Release(DateTimeOffset now, string version = "2.0.30", string channel = "") =>
        new(ManifestResolver.PublicSourceId, "Fixture.App", version, channel, "unknown", "unknown", null) { SourceUpdatedAt = now, Scope = "unknown" };
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Inventory(InstalledApp app) : IInventoryReader
    {
        public InstalledApp Current = app;
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([Current], [], DateTimeOffset.UtcNow));
    }
    private sealed class NoResolver : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException("Local projection must not resolve"); }
    private sealed class Catalog(Clock clock) : IReadOnlyCatalog
    {
        public string[] Versions = ["2.0.30"];
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["Fixture.App"]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string architecture, CancellationToken ct) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>(Versions.Select(v => Release(clock.Now, v)).ToArray());
        public VersionRelation CompareVersions(ReleaseMetadata release, string installed) => NumericReleaseVersion.Compare(release.Version, installed);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken ct) => Task.FromResult(release);
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult<Uri?>(Page);
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string source, string id, CancellationToken ct) => Task.FromResult<InstalledCopyAssessment?>(
            NativeScanFixture.Copy(app, Release(clock.Now), observedAt: clock.Now) with { UpdateAssessment = NativeScanFixture.Copy(app, Release(clock.Now), observedAt: clock.Now).UpdateAssessment! with { IsUpdateAvailable = false } });
    }
    private sealed class Handler(string version) : HttpMessageHandler
    {
        public int Calls; public HttpStatusCode Status = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var json = "{\"id\":123,\"url\":\"https://api.github.com/repos/keepassxreboot/keepassxc/releases/123\",\"html_url\":\"https://github.com/keepassxreboot/keepassxc/releases/tag/" + version + "\",\"tag_name\":\"" + version + "\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2020-01-01T00:00:00Z\"}";
            return Task.FromResult(new HttpResponseMessage(Status) { RequestMessage = request, Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
