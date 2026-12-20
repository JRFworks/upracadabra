using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class MsixReferenceActionTests
{
    private static readonly Uri Acquisition = new("https://publisher.example/marketing");
    private static readonly Uri Options = new("https://publisher.example/help/update-options");
    private static InstalledApp App => new("fixture-packaged", "Packaged fixture", "Publisher", "1.0.0.0", "x64", "user", "", ["fixture"])
        { PackageFamilyName = "Fixture.App_publisher", InstallerType = "msix" };

    private sealed class Catalog(Uri? productPage) : IReadOnlyCatalog
    {
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["Fixture.Packaged"]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, "2.0.0.0", "", arch, "unknown", null)]);
        public VersionRelation CompareVersions(ReleaseMetadata candidate, string installed) => Version.Parse(candidate.Version).CompareTo(Version.Parse(installed)) switch { > 0 => VersionRelation.Greater, < 0 => VersionRelation.Less, _ => VersionRelation.Equal };
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata selected, string scope, string type, CancellationToken ct) => Task.FromResult(selected with { InstallerType = type, Scope = scope, IsApplicable = true });
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata selected, CancellationToken ct) => Task.FromResult<Uri?>(Acquisition);
        public Task<Uri?> GetProductPageAsync(ReleaseMetadata selected, CancellationToken ct) => Task.FromResult(productPage);
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string source, string id, CancellationToken ct) =>
            Task.FromResult<InstalledCopyAssessment?>(new(InstalledCopyState.Exact, app.Identity, source, id, app.InstalledVersion, app.InstalledVersion, app.InstalledVersion, "Exact fixture; installed-aware update assessment unavailable."));
    }
    private static async Task<AppRow> Resolve(InstalledApp? app = null, Uri? page = null)
    {
        app ??= App;
        var result = await new ProviderCatalogResolver(new Catalog(page ?? Options), [], []).ResolveAsync(app, default);
        return AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task NewerMsixReferenceOffersPublisherUpdateOptionsWithoutPromisingDownloadOrStoreDelivery()
    {
        var row = await Resolve(); var now = DateTimeOffset.UtcNow;
        Assert.Equal("2.0.0.0", row.Catalog.Latest!.Version);
        Assert.Equal(VersionRelation.Greater, row.Catalog.Relation);
        Assert.Equal("1.0.0.0", row.Installed.InstalledVersion);
        Assert.Equal(InstalledCopyState.Exact, row.Catalog.InstalledCopy!.State);
        Assert.Null(row.Catalog.InstalledCopy.UpdateAssessment);
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        Assert.True(RowPresentation.HasVisibleAvailableVersion(row, now));
        Assert.Equal("Update options", RowPresentation.PageActionLabel(row, now));
        Assert.Contains("browser", RowPresentation.PageActionName(row, now), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Download", RowPresentation.PageActionName(row, now));
        Assert.DoesNotContain("Store", RowPresentation.PageActionName(row, now));
        Assert.Equal(Options, RowPresentation.GetPageUri(row, now));
        Assert.Equal(Options, row.Catalog.Latest.OfficialPage);
        Assert.StartsWith("The catalog lists a newer package. Check the publisher's update options; an automatic update target has not been confirmed.", RowDetailsFormatter.Format(row));
    }

    [Theory]
    [InlineData("https://publisher.example/setup.msix")]
    [InlineData("https://publisher.example/help?access_token=fixture")]
    [InlineData("http://publisher.example/help")]
    public async Task InvalidPackagePageCannotReplaceSafeFallback(string page)
    {
        var row = await Resolve(page: new(page));
        Assert.Equal(Acquisition, RowPresentation.GetPageUri(row, DateTimeOffset.UtcNow));
        Assert.Equal("Update options", RowPresentation.PageActionLabel(row));
    }

    [Fact]
    public async Task PackageMetadataPageReplacesTheGenericCuratedLandingPage()
    {
        var row = await Resolve();
        Assert.Equal(Options, row.Catalog.Link.Uri);
        Assert.Equal(Options, row.Catalog.Latest!.OfficialPage);
        Assert.Equal(Options, RowPresentation.GetPageUri(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task AffirmativeInstalledAwarePackageUpdateKeepsNativeAction()
    {
        var row = NativeScanFixture.Available(await Resolve());
        Assert.True(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Equal("Update", RowPresentation.NativeActionLabel(row));
        Assert.StartsWith("An automatic update is available", RowDetailsFormatter.Format(row));
    }

    [Fact]
    public async Task ExeFallbackRetainsReviewedDownloadPageAndLabel()
    {
        var row = await Resolve(App with { InstallerType = "exe", PackageFamilyName = null, ProductCode = "fixture-code" });
        Assert.Equal(Acquisition, RowPresentation.GetPageUri(row, DateTimeOffset.UtcNow));
        Assert.Equal("Release page", RowPresentation.PageActionLabel(row));
    }

    [Theory]
    [InlineData(VersionRelation.Equal)]
    [InlineData(VersionRelation.Less)]
    [InlineData(VersionRelation.Unknown)]
    public async Task NonNewerPackageDoesNotAcquireAnUpdateOptionsAction(VersionRelation relation)
    {
        var row = await Resolve();
        row = row with { Status = AppStatus.NoNewerCatalogVersion, Catalog = row.Catalog with { Relation = relation,
            Observations = row.Catalog.Observations.Select(o => o with { Relation = relation }).ToArray(),
            DisplayLatest = row.Catalog.DisplayLatest! with { Relation = relation } } };
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task PackagedReferenceDoesNotOverrideFailureOrFreshnessProtection()
    {
        var row = await Resolve();
        var failed = row with { Catalog = row.Catalog with { InstalledCopy = row.Catalog.InstalledCopy! with { State = InstalledCopyState.Failed } } };
        Assert.StartsWith("The installed update check failed.", RowDetailsFormatter.Format(failed));
        var stale = row with { IsStale = true };
        Assert.False(RowPresentation.HasPageAction(stale, DateTimeOffset.UtcNow));
        var changed = row with { Installed = row.Installed with { PackageFamilyName = "Other.App_publisher" } };
        Assert.False(RowPresentation.HasPageAction(changed, DateTimeOffset.UtcNow));
    }

    private sealed class Inventory : IInventoryReader
    { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow)); }
    private sealed class Resolver : ICatalogResolver
    { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException(); }
    [Fact]
    public async Task MixedFooterCountsNewerReleasesWithoutClaimingConfirmedUpdateAvailability()
    {
        var manual = await Resolve(); var automatic = BatchElevationTests.Review().Row; var now = DateTimeOffset.UtcNow;
        var vm = new MainWindowViewModel(new(new Inventory(), new Resolver()));
        try
        {
            vm.SetSnapshot(new([manual], [], now, now, true));
            Assert.StartsWith("1 newer release", vm.InventorySummary);
            Assert.Equal(0, vm.AutomaticUpdateCount);
            vm.SetSnapshot(new([manual, automatic], [], now, now, true));
            Assert.StartsWith("2 newer releases", vm.InventorySummary);
            Assert.Equal(1, vm.AutomaticUpdateCount);
            vm.SetSnapshot(new([automatic], [], now, now, true));
            Assert.StartsWith("1 update available", vm.InventorySummary);
        }
        finally { vm.StopDependencyChecks(); }
    }
}
