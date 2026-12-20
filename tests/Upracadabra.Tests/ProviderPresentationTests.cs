using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;
public sealed class ProviderPresentationTests
{
    private readonly Clock clock = new();
    private AppRow Row(string nativeVersion = "141.0", string vendorVersion = "142.0", CheckOutcome outcome = CheckOutcome.Success)
    {
        var app = new InstalledApp("firefox-user", "Firefox", "Mozilla", "140.0", "x86", "user", "", ["Exact fixture registration"]) { ProductCode = "product-user", InstallerType = "exe" };
        ProviderBinding Binding(string provider, string source, string package) => new(provider, source, package, "", app.Identity, app.Scope, app.Architecture, app.ProductCode, null) { InstalledVersion = app.InstalledVersion };
        var native = Binding("winget", ManifestResolver.PublicSourceId, "Mozilla.Firefox");
        var vendor = Binding("mozilla", "mozilla-product-details", "firefox-stable");
        var page = new Uri("https://www.firefox.com/en-US/download/all/desktop-release/");
        var observation = new ReleaseObservation(vendor, vendorVersion, VersionRelation.Greater, ObservationState.Fresh, clock.GetUtcNow(), null, new("https://product-details.mozilla.org/1.0/firefox_versions.json"), page, "Exact package mapping; stable feed field.");
        var result = new CatalogResult(MatchConfidence.High, outcome, new(ManifestResolver.PublicSourceId, "Mozilla.Firefox", nativeVersion, "", "unknown", "unknown", null) { Scope = "user" }, nativeVersion == "140.0" ? VersionRelation.Equal : VersionRelation.Greater, clock.GetUtcNow(), "Native exact ProductCode correlation.")
        { NativeBinding = native, Observations = [observation], DisplayLatest = observation, OfficialPageActions = [new(vendor, page, observation.CheckedAt, observation.Evidence)] };
        return NativeScanFixture.Available(AppStatusEvaluator.Evaluate(app, result, clock.GetUtcNow()));
    }
    private MainWindowViewModel Vm(params AppRow[] rows)
    {
        var vm = new MainWindowViewModel(new RefreshCoordinator(new EmptyInventory(), new NoResolver()), timeProvider: clock) { UpdatesOnly = false };
        vm.SetSnapshot(new(rows, [], clock.GetUtcNow(), clock.GetUtcNow(), true)); return vm;
    }
    [Fact] public void MetadataOnlyNewerReleaseOpensVerifiedProviderPageWithoutNativeUpdate()
    {
        var row = Row(nativeVersion: "140.0"); var vm = Vm(row);
        Assert.Equal(1, vm.UpdateCount); Assert.False(vm.CanApplyUpdate(row));
        Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out var page));
        Assert.Contains("WinGet", RowDetailsFormatter.NextStep(row, clock.GetUtcNow()));
        Assert.Equal(row.Catalog.DisplayLatest!.OfficialPage, page);
    }
    [Fact] public void FreshProviderPageSurvivesNativeCheckFailure()
    {
        var row = Row(outcome: CheckOutcome.Failed); var vm = Vm(row);
        vm.ReevaluateFreshness(); Assert.False(Assert.Single(vm.VisibleApps).IsStale);
        Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _)); Assert.False(vm.CanApplyUpdate(row));
    }
    [Fact] public void ExpiredProviderEqualityBecomesNotCheckedInsteadOfCurrent()
    {
        var row = Row(nativeVersion: "140.0", vendorVersion: "140.0");
        row = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { DisplayLatest = row.Catalog.DisplayLatest! with { Relation = VersionRelation.Equal }, Observations = [row.Catalog.DisplayLatest! with { Relation = VersionRelation.Equal }] }, clock.GetUtcNow());
        var vm = Vm(row); clock.Advance(TimeSpan.FromHours(7)); vm.ReevaluateFreshness();
        Assert.Equal(AppStatus.NotChecked, Assert.Single(vm.VisibleApps).Status); Assert.True(vm.VisibleApps[0].IsStale);
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _));
    }
    [Fact] public void AvailableVersionSortUsesPrimaryNativeTargetWhenActionable()
    {
        var a = Row(nativeVersion: "141.0", vendorVersion: "145.0");
        var b = Row(nativeVersion: "144.0", vendorVersion: "144.0"); b = b with { Installed = b.Installed with { Identity = "other" } };
        b=NativeScanFixture.Available(b);
        var vm = Vm(a, b); vm.SetSort(AppSortColumn.AvailableVersion, false);
        Assert.Equal(a.Installed.Identity, vm.VisibleApps[0].Installed.Identity); Assert.Equal("144.0", vm.VisibleApps[1].Catalog.Latest!.Version);
    }
    [Fact] public void DetailsSeparatelyNameProviderEvidenceAndNativeActionTarget()
    {
        var text = RowDetailsFormatter.Format(Row());
        Assert.Contains("Latest observed: 142.0", text); Assert.Contains("Native update target: 141.0", text);
        Assert.Contains("mozilla-product-details", text); Assert.Contains("firefox-stable", text);
        Assert.Contains("Exact package mapping; stable feed field.", text); Assert.Contains("ProductCode: product-user", text);
        Assert.Contains("Checked:", text); Assert.Contains("Fresh", text);
    }
    [Fact] public void DetailsQualifyUnavailableNativePageBesideVerifiedProviderPage()
    {
        var row = Row();
        var text = RowDetailsFormatter.Format(row);

        Assert.Contains("WinGet acquisition-page check: An official vendor page has not been verified for this record.", text);
        Assert.Contains("Official acquisition page: https://www.firefox.com/en-US/download/all/desktop-release/", text);
        Assert.Contains("Official page evidence: https://www.firefox.com/en-US/download/all/desktop-release/", text);
        Assert.Contains("Exact package mapping; stable feed field.", text);
    }
    [Fact] public void FailedAndWrongInstanceProviderPagesCannotBeOpened()
    {
        var row = Row(); var failed = row with { Catalog = row.Catalog with { Observations = [row.Catalog.DisplayLatest! with { State = ObservationState.Failed }] } };
        Assert.False(Vm(failed).TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _));
        var other = row with { Installed = row.Installed with { ProductCode = "coexisting-product" } };
        Assert.False(Vm(other).TryGetDownloadUri(MainWindowViewModel.RowKey(row), out _));
    }
    [Fact] public void MetadataOnlyUpdateShowsNewerVersionAndHonestOfficialPageStatus()
    {
        var row = Row(nativeVersion: "140.0");
        Assert.Equal("142.0", RowPresentation.AvailableVersion(row)); Assert.True(RowPresentation.HasNewerObservation(row));
        Assert.Equal("Newer release", RowPresentation.Status(row, clock.GetUtcNow()));
        Assert.Contains("Native update target: unavailable", RowPresentation.VersionTip(row));
    }
    [Theory] [InlineData(ObservationState.Failed)] [InlineData(ObservationState.Stale)] [InlineData(ObservationState.RateLimited)]
    public void FailedOrStaleProviderCannotSayUpToDate(ObservationState state)
    {
        var row = Row(nativeVersion: "140.0", vendorVersion: "140.0");
        row = row with { Status = AppStatus.NoNewerCatalogVersion, Catalog = row.Catalog with { Observations = [row.Catalog.DisplayLatest! with { State = state, Relation = VersionRelation.Equal }] } };
        Assert.NotEqual("Up to date", RowPresentation.Status(row, clock.GetUtcNow()));
    }
    [Theory] [InlineData("x86")] [InlineData("arm64")] [InlineData(null)]
    public void NativeReviewDisclosesInstalledFactsAndDelegatedVariantChoice(string? architecture)
    {
        var row = Row(); row = row with { Installed = row.Installed with { Architecture = architecture } };
        var review = new AppUpdateReview(row, "Mozilla", [], [], false, clock.GetUtcNow()) { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 };
        var text = RowPresentation.ReviewDetails(review);
        Assert.Contains("NativeInstalledAwareV1", text); Assert.Contains("WinGet chooses the installer", text);
        Assert.Contains("Installed architecture: " + (architecture ?? "unknown"), text);
        Assert.Contains("Installer variant: selected by WinGet at execution", text);
        Assert.Contains("Target: 141.0", text); Assert.DoesNotContain("Target: 142.0", text);
        Assert.Contains("MSI ProductCode changes", text);
    }
    [Fact] public void UnspecifiedSelectionDoesNotPromiseNativeInstalledAwareSelection()
    {
        var text = RowPresentation.ReviewDetails(new(Row(), "Mozilla", [], [], false, clock.GetUtcNow()));
        Assert.Contains("Selection policy: unspecified", text); Assert.DoesNotContain("WinGet chooses the installer", text);
    }
    [Fact] public void ExpiredVendorDisplayCannotMaskFreshNativeObservation()
    {
        var row = Row(); var native = row.Catalog.DisplayLatest! with { Binding = row.Catalog.NativeBinding!, Version = "141.0", CheckedAt = clock.GetUtcNow().AddHours(6), OfficialPage = null };
        row = row with { Catalog = row.Catalog with { Observations = [row.Catalog.DisplayLatest!, native], CheckedAt = native.CheckedAt } };
        var vm = Vm(row); clock.Advance(TimeSpan.FromHours(7)); vm.ReevaluateFreshness();
        var current = Assert.Single(vm.VisibleApps); Assert.False(current.IsStale);
        Assert.Equal("141.0", RowPresentation.AvailableVersion(current, clock.GetUtcNow())); Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(current), out _));
    }
    [Fact] public void NativeActionNamesOlderNativeTargetWhenVendorDisplayIsAhead()
    {
        Assert.Equal("Update", RowPresentation.NativeActionLabel(Row()));
        Assert.Equal("Update", RowPresentation.NativeActionLabel(Row(vendorVersion: "141.0")));
    }
    [Fact] public void GenericApplicabilityPreviewFalseNeedsNativeReviewWithoutClaimingNoInstaller()
    {
        var row = Row(); row = row with { Catalog = row.Catalog with { Latest = row.Catalog.Latest! with { IsApplicable = false } } };
        Assert.Equal("Update\nNative applicability needs review", RowPresentation.Status(row, clock.GetUtcNow()));
        Assert.DoesNotContain("No compatible installer", RowPresentation.Status(row, clock.GetUtcNow()));
        Assert.Equal("Update", RowPresentation.NativeActionLabel(row));
        Assert.True(Vm(row).CanApplyUpdate(row));
    }
    [Fact] public void GenericPreviewFalseAdvisoryRemainsInNativeActionTooltipAndDetails()
    {
        var row = Row(); row = row with { Catalog = row.Catalog with { Latest = row.Catalog.Latest! with { IsApplicable = false } } };
        Assert.Contains("Generic catalog preview is not installed-aware proof. Native applicability needs review.", RowPresentation.VersionTip(row));
        Assert.Contains("Generic catalog preview is not installed-aware proof. Native applicability needs review.", RowDetailsFormatter.Format(row));
        Assert.DoesNotContain("Native applicability needs review", RowPresentation.VersionTip(Row()));
    }

    [Theory][InlineData(VersionRelation.Unknown)][InlineData(VersionRelation.Greater)]
    public void NativeTargetAndPrimaryVersionAgreeWhenVendorObservationDiffers(VersionRelation relation)
    {
        var row=Row(nativeVersion:"157.0.1",vendorVersion:"158.0");
        row=row with{Catalog=row.Catalog with{DisplayLatest=row.Catalog.DisplayLatest! with{Relation=relation}}};
        Assert.True(AppUpdateEligibility.CanReview(row,clock.GetUtcNow()));
        Assert.Equal("157.0.1",RowPresentation.AvailableVersion(row));
        Assert.True(RowPresentation.HasNewerObservation(row));
        Assert.Equal("158.0",row.Catalog.DisplayLatest!.Version);
        Assert.Equal("Update",RowPresentation.NativeActionLabel(row));
        var label=new RowConverter().Convert(row,typeof(string),"SecondaryVersion",System.Globalization.CultureInfo.InvariantCulture).ToString();
        Assert.Contains("158.0",label);Assert.Contains(relation==VersionRelation.Unknown?"Reference":"Latest observed",label);
    }
    [Fact] public void ClickingTheNameAdvertisesAppDetailsAndDoesNotImplyAnExternalLink()
    {
        var row=Row();row=row with{Installed=row.Installed with{Name="Firefox - full untruncated fixture name"}};
        var tip=new RowConverter().Convert(row,typeof(string),"ProductTip",System.Globalization.CultureInfo.InvariantCulture).ToString();
        Assert.Contains(row.Installed.Name,tip);
        Assert.Contains("details",tip);
        Assert.DoesNotContain("https:",tip);
        Assert.Contains("Check now",RowDetailsFormatter.NextStep(row with { IsStale = true },clock.GetUtcNow()));
    }


    [Theory][InlineData(VersionRelation.Unknown)][InlineData(VersionRelation.Greater)]
    public void PrimaryVersionSortMatchesVisibleNativeTargets(VersionRelation relation)
    {
        var a=Row(nativeVersion:"141.0",vendorVersion:"145.0");
        a=a with{Catalog=a.Catalog with{DisplayLatest=a.Catalog.DisplayLatest! with{Relation=relation}}};
        var b=Row(nativeVersion:"144.0",vendorVersion:"144.0");b=b with{Installed=b.Installed with{Identity="other"}};
        b=NativeScanFixture.Available(b);
        var vm=Vm(a,b);vm.SetSort(AppSortColumn.AvailableVersion,false);
        Assert.Equal(a.Installed.Identity,vm.VisibleApps[0].Installed.Identity);
    }


    [Theory][InlineData(VersionRelation.Unknown)][InlineData(VersionRelation.Greater)]
    public void VersionTooltipAttributesActualObservationSeparatelyFromPrimaryAction(VersionRelation relation)
    {
        var row=Row(nativeVersion:"157.0.1",vendorVersion:"158.0");
        row=row with{Catalog=row.Catalog with{DisplayLatest=row.Catalog.DisplayLatest! with{Relation=relation}}};
        var tip=RowPresentation.VersionTip(row);
        Assert.Contains("Latest observed: 158.0 (mozilla)",tip);
        Assert.Contains("Native update target: 157.0.1",tip);
        Assert.DoesNotContain("Latest observed: 157.0.1 (mozilla)",tip);
    }

    private sealed class Clock : TimeProvider { private DateTimeOffset now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => now; public void Advance(TimeSpan amount) => now += amount; }
    private sealed class EmptyInventory : IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow)); }
    private sealed class NoResolver : ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException("Local presentation must not resolve metadata."); }
}
