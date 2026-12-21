using Upracadabra.App;
using Upracadabra.App.Updates;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Updates;
using Xunit;

namespace Upracadabra.Tests;

public class OwnReleaseScanTests : ISelfUpdateBackend, IInventoryReader, ICatalogResolver
{
    private const string Key = "{D7A67FE3-EC90-4F6C-9E39-27EA940C0197}_is1";
    private readonly string root = AppContext.BaseDirectory;
    private readonly SelfUpdatePolicy policy = new("JRF.Upracadabra", "win-x64-stable", "x64", "1.2.3", OwnReleaseSources.PublicRepository);
    private string? published = "1.2.4";
    private int checks, downloads, launches;
    private bool fail, incomplete;
    private TaskCompletionSource? hold;
    public string? PublishedVersion => published;
    async Task<SelfUpdateOffer?> ISelfUpdateBackend.CheckAsync(CancellationToken token)
    {
        checks++;
        if (hold is not null) await hold.Task.WaitAsync(token);
        if (fail) throw new HttpRequestException();
        return published is not null && Version.Parse(published) > Version.Parse(policy.CurrentVersion)
            ? new(Guid.NewGuid(), policy.PackageId, published, policy.Channel, policy.Architecture, policy.FeedDirectory) : null;
    }
    Task ISelfUpdateBackend.DownloadAndValidateAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken token)
    { downloads++; return Task.CompletedTask; }
    Task<InstallerHandoffResult> ISelfUpdateBackend.LaunchInstallerAsync(SelfUpdateOffer offer, CancellationToken token)
    { launches++; return Task.FromResult(InstallerHandoffResult.Started); }

    private InstalledApp Installed(bool preview = true) => RegistryInventoryParser.Parse(new(Key,
        preview ? "Upracadabra! 1.2.3 preview" : "Upracadabra! version 1.2.3", policy.CurrentVersion, "JRFworks",
        "machine", "64", false, root))! with { InstallerType = "exe", ProductCode = Key };
    Task<InventorySnapshot> IInventoryReader.ReadAsync(CancellationToken token) =>
        Task.FromResult(incomplete ? new InventorySnapshot([], ["Missing inventory"], DateTimeOffset.UtcNow) :
            new InventorySnapshot([Installed()], [], DateTimeOffset.UtcNow));
    Task<CatalogResult> ICatalogResolver.ResolveAsync(InstalledApp app, CancellationToken token) =>
        Task.FromResult(new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture"));
    private (MainWindowViewModel Model, OwnUpdateController Updates) Compose(bool startup = true, SnapshotCache? cache = null)
    {
        var prefs = new ScanPreferences();
        prefs.Save(new(AtStartup: startup, CheckStore: false));
        var controller = new OwnUpdateController(new(this, policy, () => true));
        var vm = new MainWindowViewModel(new RefreshCoordinator(this, this, preferences: prefs), cache)
        {
            OwnScanner = new(controller, root, preview: true), AllApps = true
        };
        return (vm, controller);
    }

    [Fact]
    public void IconFollowsSetupAndPackageIdentityWithoutGrantingUpdatePermission()
    {
        var registration = Installed();
        var row = new AppRow(registration, new(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture"), AppStatus.Unmatched, false);
        Assert.True(RowPresentation.HasOwnIcon(row, null));
        Assert.True(RowPresentation.HasOwnIcon(row with { Installed = Installed(false), IsStale = true }, null));
        var registryOnly = registration with { ProductCode = null, InstallerType = null };
        Assert.True(RowPresentation.HasOwnIcon(row with { Installed = registryOnly, IsStale = true }, null));
        Assert.False(RowPresentation.IsDesktopPreview(row with { Installed = registryOnly }));
        Assert.False(RowPresentation.CanReviewOwnUpdate(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasOwnIcon(row with { Catalog = row.Catalog with { IdentityConflict = true } }, null));
        foreach (var invalid in new[] { registration with { IdentityEvidence = [] }, registration with { Publisher = "Another" },
            registryOnly with { IdentityEvidence = [registration.IdentityEvidence.Single() with { Key = "Unrelated" }] },
            registration with { ProductCode = "Other" }, registration with { ConflictingVersions = true },
            registration with { IdentityEvidenceIncomplete = true } })
            Assert.False(RowPresentation.HasOwnIcon(row with { Installed = invalid }, null));

        const string family = "Sample.App_123456789abcd";
        var package = row with { Installed = registration with { PackageFamilyName = family, InstallerType = "msix",
            ProductCode = null, IdentityEvidence = [], Scope = "user" } };
        Assert.True(RowPresentation.HasOwnIcon(package, family));
        Assert.False(RowPresentation.HasOwnIcon(package, null));
        Assert.False(RowPresentation.HasOwnIcon(package, "Sample.Other_123456789abcd"));
    }

    [Fact]
    public async Task ManualScanFindsOneCurrentInstallationAndRequiresItsExactLiveOffer()
    {
        var (model, controller) = Compose(startup: false);
        await model.InitializeAsync();
        Assert.Equal(0, checks);
        await model.RefreshAsync();
        Assert.Equal(1, model.TotalCount);
        var row = Assert.Single(model.VisibleApps);
        Assert.Empty(model.AutomaticUpdateQueue);
        Assert.False(model.CanApplyUpdate(row));
        if (UpdateDistribution.IsStore)
        {
            Assert.Null(row.OwnRelease);
            Assert.Equal(0, checks);
            Assert.False(model.CanReviewOwnUpdate(row));
            return;
        }
        Assert.Equal(1, checks);
        Assert.Equal(1, model.UpdateCount);
        Assert.Equal(0, model.UnresolvedCount);
        Assert.True(RowPresentation.HasOwnIcon(row, null));
        Assert.Equal("1.2.4", RowPresentation.AvailableVersion(row));
        Assert.True(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.True(model.CanReviewOwnUpdate(row));
        Assert.False(model.CanReviewOwnUpdate(row with { }));
        Assert.False(RowPresentation.CanReviewOwnUpdate(row, DateTimeOffset.UtcNow.AddHours(1)));
        var action = AppDetailsAction.For(row, DateTimeOffset.UtcNow);
        Assert.Equal(DetailRoute.SelfUpdate, action.Route);
        Assert.Equal("Update", action.Label);
        Assert.True(model.CanUseDetailsAction(row, action));
        model.UpdatesOnly = true;
        Assert.Same(row, Assert.Single(model.VisibleApps));
        Assert.Equal(0, downloads);
        Assert.Equal(0, launches);
        await model.RefreshAsync();
        Assert.False(model.CanReviewOwnUpdate(row));
        Assert.True(model.CanReviewOwnUpdate(Assert.Single(model.VisibleApps)));
        Assert.Equal(2, checks);
        using (model.TryBeginUpdateCommand()) Assert.False(model.CanReviewOwnUpdate(Assert.Single(model.VisibleApps)));
        await controller.InstallAsync();
        Assert.Equal(1, downloads);
        Assert.Equal(1, launches);
        Assert.False(model.CanReviewOwnUpdate(Assert.Single(model.VisibleApps)));
    }

    [Theory]
    [InlineData("1.2.2", false, AppStatus.InstalledNewer, "1.2.2")]
    [InlineData("1.2.3", false, AppStatus.NoNewerCatalogVersion, "1.2.3")]
    [InlineData(null, false, AppStatus.Unmatched, "published")]
    [InlineData(null, true, AppStatus.CheckFailed, "GitHub")]
    public async Task OnlyNewerVerifiedReleasesCanInstall(string? version, bool error, AppStatus status, string detail)
    {
        published = version;
        fail = error;
        var (model, controller) = Compose();
        await model.InitializeAsync();
        var row = Assert.Single(model.VisibleApps);
        if (!UpdateDistribution.IsStore)
        {
            Assert.Equal(status, row.Status);
            Assert.Contains(detail, RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow));
            Assert.Equal(status == AppStatus.NoNewerCatalogVersion, RowPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        }
        Assert.False(model.CanReviewOwnUpdate(row));
        Assert.Empty(model.DetectedUpdates);
        Assert.Null(controller.Offer);
        await controller.InstallAsync();
        Assert.Equal(0, downloads);
        Assert.Equal(0, launches);
    }

    [Fact]
    public void OnlyTheExactRunningSetupRegistrationCanOwnAnOffer()
    {
        var scanner = new OwnReleaseScanner(Compose().Updates, root, preview: true);
        var installed = Installed();
        Assert.Equal(!UpdateDistribution.IsStore, scanner.Matches(installed));
        var stable = new OwnReleaseScanner(Compose().Updates, root, preview: false);
        Assert.Equal(!UpdateDistribution.IsStore, stable.Matches(Installed(false)));
        Assert.False(stable.Matches(installed));
        var witness = installed.IdentityEvidence.Single();
        foreach (var other in new[] { Installed(false), installed with { ProductCode = "other" },
            installed with { Publisher = "Someone else" }, installed with { InstalledVersion = "1.0.0" },
            installed with { ConflictingVersions = true }, installed with { PackageFamilyName = "Example_1234567891234" },
            installed with { IdentityEvidence = [] }, installed with { IdentityEvidence = [witness, witness] },
            installed with { IdentityEvidence = [witness with { PayloadRoot = Path.Combine(root,"other") }] },
            installed with { IdentityEvidence = [witness with { PayloadRoot = null }] } })
            Assert.False(scanner.Matches(other));
    }

    [Fact]
    public async Task MissingInventoryCannotReauthorizeTheLastSetupRegistration()
    {
        var (model, _) = Compose();
        await model.InitializeAsync();
        var first = Assert.Single(model.VisibleApps);
        Assert.Equal(!UpdateDistribution.IsStore, model.CanReviewOwnUpdate(first));
        incomplete = true;
        await model.RefreshAsync();
        var retained = Assert.Single(model.VisibleApps);
        Assert.True(retained.IsStale);
        Assert.Null(retained.OwnRelease);
        Assert.False(model.CanReviewOwnUpdate(first));
        Assert.False(model.CanReviewOwnUpdate(retained));
        Assert.Empty(model.DetectedUpdates);
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task AmbiguousOrDuplicateRegistrationsNeverReceiveAnOffer()
    {
        var scanner = new OwnReleaseScanner(Compose().Updates, root, preview: true);
        var result = await scanner.CheckAsync(TimeProvider.System, default);
        var now = DateTimeOffset.UtcNow;
        var row = new AppRow(Installed(), new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched,
            null, VersionRelation.Unknown, now, "fixture"), AppStatus.Unmatched, false);
        foreach (AppRow[] group in new AppRow[][] {
            [row, row with { }], [row with { IsStale = true }],
            [row with { Catalog = row.Catalog with { IdentityConflict = true } }],
            [row with { Status = AppStatus.Ambiguous, Catalog = row.Catalog with { Confidence = MatchConfidence.Ambiguous } }]
        })
        {
            var scan = new AppSnapshot(group, [], now, now, true);
            Assert.Same(scan, scanner.Attach(scan, result));
        }
    }

    [Fact]
    public async Task CancelledRescanCannotReuseTheEarlierReleaseAndTheCacheHasNoInstallAuthority()
    {
        var folder = Directory.CreateTempSubdirectory("upr-compare-");
        try
        {
            var cache = new SnapshotCache(folder.FullName);
            var (model, _) = Compose(cache: cache);
            await model.InitializeAsync();
            var initial = Assert.Single(model.VisibleApps);
            var saved = await cache.LoadAsync(default);
            Assert.Null(Assert.Single(saved!.Rows).OwnRelease);
            if (UpdateDistribution.IsStore) { Assert.Equal(0, checks); return; }
            Assert.True(model.CanReviewOwnUpdate(initial));
            hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = model.RefreshAsync();
            model.CancelRefresh();
            await next.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(model.CanReviewOwnUpdate(initial));
            Assert.Empty(model.DetectedUpdates);
        }
        finally { folder.Delete(true); }
    }
}
