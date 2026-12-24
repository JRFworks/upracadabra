using System.Globalization;
using System.Text.Json;
using System.Windows;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class IndividualUpdateExperienceTests
{
    private static AppSnapshot Scan(params AppRow[] rows) => new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true);

    private sealed class SampleScan(AppRow[] rows) : IInventoryReader, ICatalogResolver
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new InventorySnapshot(rows.Select(row => row.Installed).ToArray(), [], DateTimeOffset.UtcNow));
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) =>
            Task.FromResult(rows.Single(row => InstalledInstanceKey.For(row.Installed) == InstalledInstanceKey.For(app)).Catalog);
    }

    private static MainWindowViewModel Show(params AppRow[] rows)
    {
        var source = new SampleScan(rows);
        var model = new MainWindowViewModel(new(source, source));
        model.SetSnapshot(Scan(rows));
        return model;
    }

    [Fact]
    public void RoutineGapsBelongInDetailsButAnUnavailableScanCannotClaimSuccess()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new InstalledApp("one", "Editor", "Fixture", "1.0", null, "user", null, []);
        var checkedApp = new AppRow(first, new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Demo.Editor", "1.0", "", "x64", "exe", null),
            VersionRelation.Equal, now, "Fixture"), AppStatus.NoNewerCatalogVersion, false);
        var other = new AppRow(first with { Identity = "other", Name = "Other" },
            new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, now, "Fixture"),
            AppStatus.Unmatched, false);
        var model = Show(checkedApp, other);
        Assert.Equal("No updates found.", model.EmptyMessage);
        Assert.StartsWith("No updates found", model.ScanSummary);
        Assert.Equal(1, model.AllAppsCount);
        Assert.Equal(1, model.UnresolvedReasons["No matching source"]);
        model.ShowAdditionalApps = true;
        Assert.Equal(2, model.AllAppsCount);
        Assert.Equal(1, model.UnresolvedCount);
        model.SearchText = "example";
        Assert.Contains("search", model.EmptyMessage);
        model.SearchText = "";
        foreach (var failed in new[] { other, checkedApp with { IsStale = true }, other with { Status = AppStatus.CheckFailed } })
        {
            model.SetSnapshot(Scan(failed));
            Assert.False(model.HasUpdateResults);
            Assert.Contains("No update results", model.ScanSummary);
            Assert.Contains("See scan details", model.EmptyMessage);
        }
    }

    [Fact]
    public void OneClickNeedsAnExplicitPreferenceCurrentRowAndUnchangedPreparedTarget()
    {
        var model = Show(BatchElevationTests.Review().Row);
        var clicked = Assert.Single(model.VisibleApps);
        var review = NativeScanFixture.Prepared(clicked);
        Assert.False(model.CanStartPreparedUpdate(clicked, review));
        Assert.True(model.TrySaveOptions(model.Options with { ConfirmIndividualUpdates = false }));
        Assert.True(model.CanStartPreparedUpdate(clicked, review));
        Assert.False(model.CanStartPreparedUpdate(clicked with { }, review));
        var terms = new UpdateAgreement("Agreement", "Review before updating", "");
        var target = review.Row.Catalog.NativeTargetProof!;
        foreach (var changed in new[]
        {
            review with { SourceConsentRequired = true },
            review with { SourceAgreements = [terms] },
            review with { PackageAgreements = [terms] },
            review with { MaterialEffects = new("client", "summary", "details", "installation") },
            review with { SelectionMode = NativeSelectionMode.Unspecified },
            review with { Row = clicked },
            review with { Row = review.Row with { Catalog = review.Row.Catalog with {
                NativeTargetProof = target with { ObservedAt = DateTimeOffset.UtcNow.AddHours(-1) } } } },
            review with { Row = review.Row with { Catalog = review.Row.Catalog with {
                NativeTargetProof = target with { SelectedTarget = target.SelectedTarget with { Version = "3.0" } } } } }
        }) Assert.False(model.CanStartPreparedUpdate(clicked, changed));
        model.SearchText = "hidden";
        Assert.False(model.CanStartPreparedUpdate(clicked, review));
        model.SearchText = "";
        model.SetSnapshot(Scan(clicked, clicked));
        Assert.False(model.CanStartDirectly(model.VisibleApps.First()));
    }

    [Fact]
    public async Task PythonSetupHonorsOneClickOnlyForTheSameVerifiedCopy()
    {
        var model = Show(await PythonMaintenanceTests.VerifiedRow());
        var clicked = Assert.Single(model.VisibleApps);
        var review = new AppUpdateReview(clicked, clicked.Installed.Publisher, [], [], false, DateTimeOffset.UtcNow)
            { SelectionMode = NativeSelectionMode.PythonSetupV1, RequiresAdministratorApproval = true };
        Assert.True(model.TrySaveOptions(model.Options with { ConfirmIndividualUpdates = false }));
        Assert.True(model.CanStartPreparedUpdate(clicked, review));
        Assert.False(model.CanStartPreparedUpdate(clicked, review with { Row = clicked with { } }));
        Assert.False(AppUpdateEligibility.CanBatch(clicked, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task MatchingLocalAppsHaveAnOpenActionAndKeepThePublisherLink()
    {
        var firefox = await IndependentProviderUiFixtures.FirefoxClientAsync();
        var resolve = IndependentProviderUiFixtures.ResolveClient();
        var now = DateTimeOffset.UtcNow;
        var model = Show();
        var probe = 0;
        var live = MainWindowViewModel.AttachLocalClients(Scan(firefox, resolve), now, _ => { probe++; return true; }, default);
        Assert.Equal(2, probe);
        model.SetSnapshot(live);
        Assert.Equal(1, model.ReviewCount);
        Assert.Equal(1, model.UpdateCount);
        Assert.Empty(model.Plan.Selected);
        foreach (var row in model.VisibleApps)
        {
            var mozilla = row.Installed.Name.StartsWith("Mozilla", StringComparison.Ordinal);
            var action = AppDetailsAction.For(row, now);
            Assert.Equal(new AppDetailsAction(DetailRoute.OpenApp, mozilla ? "Open Firefox" : "Open Resolve"), action);
            Assert.True(model.CanUseDetailsAction(row, action));
            Assert.False(model.CanUseDetailsAction(row with { }, action));
            Assert.Contains(mozilla ? "About Firefox" : "Check for Updates", RowDetailsFormatter.NextStep(row, now));
            Assert.NotNull(AppDetailsAction.ProductPage(row, now));
            Assert.False(RowPresentation.CanReviewHere(row, now));
            var converter = new RowConverter();
            object Value(string key) => converter.Convert(row, typeof(object), key, CultureInfo.InvariantCulture);
            Assert.Equal(action.Label, Value("ExternalLabel"));
            Assert.Equal(Visibility.Visible, Value("PageActionVisible"));
            Assert.Equal(Visibility.Collapsed, Value("PageArrowVisible"));
            Assert.Equal(Visibility.Collapsed, Value("ApplyVisible"));
            Assert.DoesNotContain(nameof(CatalogResult.LocalAppVerified), JsonSerializer.Serialize(row));
            Assert.Null(RowPresentation.LocalClient(row, now.AddDays(1)));
            Assert.Null(RowPresentation.LocalClient(row with { IsStale = true }, now));
            Assert.Null(RowPresentation.LocalClient(row with { FollowUp = PreviousUpdate.Restart }, now));
            Assert.Null(RowPresentation.LocalClient(row with { Catalog = row.Catalog with { IdentityConflict = true } }, now));
        }
        var unavailable = MainWindowViewModel.AttachLocalClients(live, now, _ => false, default);
        Assert.All(unavailable.Rows, row => Assert.Equal(DetailRoute.Page, AppDetailsAction.For(row, now).Route));
        var duplicate = MainWindowViewModel.AttachLocalClients(Scan(resolve, resolve), now, _ => throw new InvalidOperationException(), default);
        Assert.All(duplicate.Rows, row => Assert.False(row.Catalog.LocalAppVerified));
        Assert.Throws<OperationCanceledException>(() => MainWindowViewModel.AttachLocalClients(live, now, _ => true, new(true)));
    }

    [Fact]
    public async Task FirefoxCanOpenAnUnconfirmedCopyWithoutInventingAnUpdateOrNeedingAWebLink()
    {
        var row = await IndependentProviderUiFixtures.FirefoxClientAsync();
        var reference = row.Catalog.DisplayLatest! with { Version = row.Installed.InstalledVersion };
        var now = DateTimeOffset.UtcNow;
        row = row with { Catalog = row.Catalog with { DisplayLatest = reference, Observations = [reference],
            OfficialPageActions = [], LocalAppVerified = true } };
        Assert.Equal(DetailRoute.OpenApp, AppDetailsAction.For(row, now).Route);
        Assert.True(RowPresentation.HasPageAction(row, now));
        Assert.False(RowPresentation.NeedsFirefoxReview(row, now));
        Assert.False(RowPresentation.HasNewerObservation(row, now));
        Assert.Equal(0, Show(row).UpdatesListCount);
        Assert.Equal(FirefoxReleaseEvidence.Guide, AppDetailsAction.ProductPage(row, now));
    }

    [Theory]
    [InlineData(StoreCheckOutcome.Current)]
    [InlineData(StoreCheckOutcome.UpdateAvailable)]
    public void AStoreDecisionTakesPriorityOverLaunchingTheApp(StoreCheckOutcome decision)
    {
        var row = IndependentProviderUiFixtures.ResolveClient();
        var now = DateTimeOffset.UtcNow;
        var app = row.Installed;
        var store = new StoreAssessment(decision, StorePreferencePolicy.RuleId, "22608.1401.7.0",
            UpdatePlanningRequest.Fingerprint(app), StoreIdentityKind.DesktopProduct, "9ABCDEFGHIJK",
            app.ProductCode!, app.InstalledVersion!, "machine", "unknown", now, "Fixture")
            { CatalogSourceId = StorePreferencePolicy.StoreCatalogId };
        row = row with { Catalog = row.Catalog with { Store = store, LocalAppVerified = true } };
        Assert.Equal(decision, StorePreferencePolicy.GetOpinion(row, now));
        Assert.Null(RowPresentation.LocalClient(row, now));
        Assert.Equal(decision == StoreCheckOutcome.Current ? DetailRoute.None : DetailRoute.Store,
            AppDetailsAction.For(row, now).Route);
    }

    [Fact]
    public void AnEligibleChromeUpdateBeatsTheClientAndManualChecksWorkWithoutAWebsite()
    {
        const string name = "Google Chrome", publisher = "Google LLC", version = "120.0.1000.1";
        var now = DateTimeOffset.UtcNow;
        var app = new InstalledApp("fixture", name, publisher, version, "x64", "machine", "", ["Fixture"])
        {
            ProductCode = name, InstallerType = "exe",
            IdentityEvidence = [new("registry", name, name, publisher, version, "machine", "32")]
        };
        var release = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Google.Chrome.EXE", "120.0.1000.2", "", "x64", "exe", null)
            { Scope = "machine", IsApplicable = true };
        var binding = new ProviderBinding("winget", release.SourceId, release.PackageId, app.Channel,
            app.Identity, app.Scope, app.Architecture, name, null) { InstalledVersion = version };
        var offer = new ReleaseObservation(binding, release.Version, VersionRelation.Greater, ObservationState.Fresh,
            now, null, null, null, "Fixture");
        var catalog = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, release, VersionRelation.Greater, now, "Fixture")
        {
            DisplayLatest = offer, Observations = [offer], NativeBinding = binding, LocalAppVerified = true
        };
        var manual = AppStatusEvaluator.Evaluate(app, catalog, now);
        Assert.Null(RowPresentation.GetPageUri(manual, now));
        Assert.Equal("Open Chrome", AppDetailsAction.For(manual, now).Label);
        var automatic = NativeScanFixture.Available(manual);
        Assert.Equal(DetailRoute.Review, AppDetailsAction.For(automatic, now).Route);
        Assert.False(RowPresentation.HasPageAction(automatic, now));
        Assert.Null(RowPresentation.LocalClient(manual with { Catalog = catalog with { NativeBinding = null } }, now));
    }

    [Fact]
    public async Task ANewScanMustReestablishLocalLaunchEvidence()
    {
        var source = new SampleScan([IndependentProviderUiFixtures.ResolveClient()]);
        var calls = 0;
        var model = new MainWindowViewModel(new(source, source)) { VerifyClient = _ => ++calls == 1 };
        await model.RefreshAsync();
        var row = Assert.Single(model.VisibleApps);
        var open = AppDetailsAction.For(row, DateTimeOffset.UtcNow);
        Assert.Equal(DetailRoute.OpenApp, open.Route);
        Assert.True(model.CanUseDetailsAction(row, open));
        await model.RefreshAsync();
        Assert.False(model.CanUseDetailsAction(row, open));
        Assert.Equal(DetailRoute.Page, AppDetailsAction.For(Assert.Single(model.VisibleApps), DateTimeOffset.UtcNow).Route);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void WrongScopeVersionOrAmbiguousEvidenceCannotSelectAProgram()
    {
        var app = IndependentProviderUiFixtures.ResolveClient().Installed;
        foreach (var wrong in new[]
        {
            app with { Scope = "user" }, app with { ObservedChannels = ["beta"] },
            app with { IdentityEvidenceIncomplete = true }, app with { PackageFamilyName = "Other" },
            app with { Publisher = "Unknown" }, app with { ProductCode = @"..\Other" },
            app with { InstalledVersion = "19.1.30001" }, app with { ObservedVersions = ["18.2"] },
            app with { IdentityEvidence = [app.IdentityEvidence[0], app.IdentityEvidence[0]] },
            app with { CatalogPackageId = @"ARP\Machine\X64\Other" },
            app with { ConflictingVersions = true }
        })
        {
            Assert.Null(InstalledAppLauncher.Identify(wrong));
            Assert.False(InstalledAppLauncher.WithVerifiedClient(wrong, _ => throw new Xunit.Sdk.XunitException("Unexpected action")));
        }
        Assert.True(InstalledAppLauncher.MatchesVersion(UpdateClient.Resolve, "19.1.20003", "19.1.2.3"));
        Assert.False(InstalledAppLauncher.MatchesVersion(UpdateClient.Resolve, "19.1.20003", "19.1.2.4"));
        Assert.True(InstalledAppLauncher.MatchesVersion(UpdateClient.GHub, "2025.3.123", "2025.3"));
        Assert.False(InstalledAppLauncher.MatchesVersion(UpdateClient.GHub, "2025.3.123", "2025.4"));
        Assert.False(InstalledAppLauncher.MatchesVersion(UpdateClient.Firefox, "128.1", "128.2"));
    }
}
