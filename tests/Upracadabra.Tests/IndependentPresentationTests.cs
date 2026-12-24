using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
using System.Globalization;
using System.Windows;
using System.Xml.Linq;

namespace Upracadabra.Tests;
public sealed class IndependentPresentationTests
{
    internal static async Task<AppRow> Reference(bool comparable = false, string? raw = "128.10.0")
    {
        var app = comparable ? IndependentInventoryBindingTests.Notepad(raw) : IndependentInventoryBindingTests.Firefox(false);
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(),
            [new FixtureProvider(GitHubReleaseProvider.Id), new FixtureProvider(MozillaReleaseProvider.Id)], DefaultMetadataProviders.Mappings);
        var result = await resolver.ResolveAsync(app, default);
        return AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
    }
    [Fact] public async Task ProductOnlyReferenceKeepsComparisonLimitWithoutExtraReferenceCaption()
    {
        var row = await Reference();
        Assert.Equal("Check Firefox", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Contains("Installed channel unknown; comparison unavailable", RowPresentation.VersionTip(row));
        Assert.Contains("Installed channel unknown; comparison unavailable", RowDetailsFormatter.Format(row));
        Assert.False(RowPresentation.HasNewerObservation(row));
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" \t")] [InlineData("version 8.7")]
    public async Task ProvenChannelWithUnsupportedRawVersionNamesVersionLimit(string? raw)
    {
        var row = await Reference(true, raw);
        Assert.Equal("Version unverified", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Contains("Installed version cannot be compared; comparison unavailable", RowPresentation.VersionTip(row));
        Assert.DoesNotContain("Installed channel unknown", RowPresentation.VersionTip(row));
        Assert.StartsWith("This release is a reference; the installed version could not be compared.",RowDetailsFormatter.Format(row));
        Assert.Equal("Release reference page",RowPresentation.PageActionLabel(row));
        Assert.Equal(raw, row.Installed.InstalledVersion);
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" \t")]
    public async Task BlankInstalledValueIsExplicitUnknownInTooltipAndDetails(string? raw)
    {
        var row = await Reference(true, raw);
        Assert.Contains("Installed: Unknown", RowPresentation.VersionTip(row));
        Assert.Contains("Installed: Unknown", RowDetailsFormatter.Format(row));
    }
    [Fact] public async Task RawConflictDetailsDistinguishNullEmptyWhitespaceAndKnownObservations()
    {
        var row = await Reference(true, "8.7");
        row = row with { Installed = row.Installed with { InstalledVersion = null, ConflictingVersions = true, ObservedVersions = [null, "", " \t", "8.7", "8.7\n"] } };
        var text = RowDetailsFormatter.Format(row);
        Assert.Contains("Unknown (missing)", text); Assert.Contains("Unknown (empty)", text);
        Assert.Contains("Unknown (whitespace: \" \\t\")", text);
        Assert.Contains("\"8.7\\n\"", text);
        Assert.Null(row.Installed.ObservedVersions[0]); Assert.Equal(" \t", row.Installed.ObservedVersions[2]);
    }
    [Fact] public async Task ReferenceDetailsSeparateInstalledAndProviderReleaseChannelsAndWitness()
    {
        var row = await Reference(); var text = RowDetailsFormatter.Format(row);
        Assert.Contains("Installed channel: unknown", text); Assert.Contains("Release channel: stable", text);
        Assert.Contains("Independent installed-product proof", text);
        Assert.Contains(row.Installed.IdentityEvidence[0].Key, text);
        Assert.Contains("Native update target: unavailable", text);
    }
    [Fact] public async Task ConflictingIdentityDetailsExplainCurrentWitnessesWithoutProviderObservations()
    {
        var row = (await IndependentProviderUiFixtures.CreateCasesAsync()).Single(x => x.Name == "conflicting-identity").Row;
        Assert.True(row.Catalog.IdentityConflict); Assert.Empty(row.Catalog.Observations);
        var text = RowDetailsFormatter.Format(row);
        Assert.Contains("Identity conflict: installed identity observations disagree or are incomplete; product identity remains unresolved.", text);
        Assert.Contains("Current installed identity observations (unresolved)", text);
        Assert.Contains("Notepad++ | Notepad++ (64-bit x64) | Notepad++ Team | machine | view 64 | raw version 8.7.9", text);
        Assert.Contains("Notepad++ | Notepad++ (64-bit x64) | Contradictory fixture publisher | machine | view 64 | raw version 8.7.9", text);
        Assert.Contains("Installed channel observation: unknown | Retained channel observations: none", text);
        Assert.True(text.IndexOf("Identity conflict:", StringComparison.Ordinal) < text.IndexOf("Latest observed:", StringComparison.Ordinal));
        Assert.DoesNotContain("Independent installed-product proof", text);
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Equal(Visibility.Collapsed, Convert(row, "ApplyVisible"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "PageActionVisible"));
    }
    [Fact] public async Task UnresolvedChannelDetailsRetainCurrentMsiContextWithoutProviderObservations()
    {
        var app = (await IndependentProviderUiFixtures.CreateCasesAsync()).Single(x => x.Name == "unknown-keepass-channel").Row.Installed
            with { Channel = "stable", ObservedChannels = ["stable", "snapshot"] };
        var result = await new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(),
            [new FixtureProvider(GitHubReleaseProvider.Id)], DefaultMetadataProviders.Mappings).ResolveAsync(app, default);
        Assert.True(result.IdentityConflict); Assert.Empty(result.Observations);
        var text = RowDetailsFormatter.Format(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow));
        Assert.Contains("Current installed identity observations (unresolved)", text);
        Assert.Contains("msi: {11111111-2222-3333-4444-555555555555} | KeePassXC | KeePassXC Team | machine", text);
        Assert.Contains("MSI family {88785A72-3EAE-4F29-89E3-BC6B19BA9A5B} | product state 5", text);
        Assert.Contains("Installed channel observation: stable | Retained channel observations: stable, snapshot", text);
        Assert.DoesNotContain("Independent installed-product proof", text);
    }
    [Fact] public async Task MissingProviderObservationDetailsLabelCurrentWitnessesUnresolved()
    {
        var original = await Reference();
        var row = original with { Catalog = original.Catalog with { Observations = [], DisplayLatest = null, OfficialPageActions = [] } };
        var text = RowDetailsFormatter.Format(row);
        Assert.Contains("Provider observations: unavailable; retained installed identity observations are unresolved.", text);
        Assert.Contains("Current installed identity observations (unresolved)", text);
        Assert.Contains("Mozilla Firefox 128.10.0 (x64 en-US) | Mozilla Firefox (x64 en-US) | Mozilla | user | view 64", text);
        Assert.DoesNotContain("Identity conflict:", text); Assert.DoesNotContain("Independent installed-product proof", text);
    }
    [Fact] public async Task ConflictingDetailsSeparateCurrentWitnessesFromRetainedBindingObservations()
    {
        var original = await Reference(true, "8.7.9");
        var current = original.Installed with { IdentityEvidence = [original.Installed.IdentityEvidence[0], original.Installed.IdentityEvidence[0] with { Publisher = "Contradictory publisher" }] };
        var row = original with { Installed = current, Catalog = original.Catalog with { IdentityConflict = true } };
        var text = RowDetailsFormatter.Format(row);
        Assert.Contains("Current installed identity observations (unresolved)", text);
        Assert.Contains("Contradictory publisher", text);
        Assert.Contains("Retained independent binding observations (unresolved)", text);
        Assert.DoesNotContain("Independent installed-product proof", text);
        Assert.Contains("binding changed. Select Check now", text);
    }
    private static object Convert(AppRow row, string property) => new RowConverter().Convert(row, typeof(object), property, CultureInfo.InvariantCulture);
    [Fact] public async Task WpfConverterShowsReferenceVersionWithoutComparisonArrow()
    {
        var row = await Reference();
        Assert.Equal(Visibility.Visible, Convert(row, "AvailableVisible"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "NewerVisible"));
        Assert.Equal("141.0", Convert(row, "Available"));
        Assert.Equal(Visibility.Visible, Convert(row, "PageActionVisible"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "StatusNoApplyVisible"));
        Assert.Equal("Check Firefox", Convert(row, "PageActionLabel"));
        Assert.Contains("Release channel unconfirmed", Convert(row, "PageActionName").ToString());
    }
    [Fact]
    public async Task OnlyANewerUnconfirmedFirefoxReferenceNeedsAChannelCheck()
    {
        var row = await Reference();
        var now = DateTimeOffset.UtcNow;
        Assert.True(RowPresentation.NeedsFirefoxReview(row, now));
        Assert.Equal(FirefoxReleaseEvidence.Guide, RowPresentation.GetPageUri(row, now));
        Assert.Equal(FirefoxReleaseEvidence.Guide, AppDetailsAction.ProductPage(row, now));
        Assert.False(RowPresentation.CanReviewHere(row, now));
        Assert.False(RowPresentation.NeedsFirefoxReview(row, now.AddDays(1)));
        Assert.False(RowPresentation.NeedsFirefoxReview(await Reference(true, "8.7"), now));
        foreach (var text in new[] { "128.10.0", "127.1", "unknown" })
        {
            var reference = row.Catalog.DisplayLatest! with { Version = text };
            Assert.False(RowPresentation.NeedsFirefoxReview(row with
                { Catalog = row.Catalog with { DisplayLatest = reference, Observations = [reference] } }, now));
        }
        foreach (var other in new[]
        {
            row with { IsStale = true }, row with { Status = AppStatus.CheckFailed },
            row with { Installed = row.Installed with { Channel = "esr" } },
            row with { Installed = row.Installed with { ObservedChannels = ["beta"] } },
            row with { Catalog = row.Catalog with { Observations = [] } },
            row with { Catalog = row.Catalog with { IdentityConflict = true } }
        }) Assert.False(RowPresentation.NeedsFirefoxReview(other, now));
    }

    [Fact] public async Task NativeTargetRemainsActionableBesideUnknownVendorReference()
    {
        var row = await Reference(); var app = row.Installed with { ProductCode = row.Installed.IdentityEvidence[0].Key, Channel = "" };
        var proof = IndependentIdentityRules.Resolve(app).Proof!;
        var binding = IndependentIdentityRules.Bind(app, proof, DefaultMetadataProviders.Mappings[0]);
        var observation = row.Catalog.DisplayLatest! with { Binding = binding };
        var native = new ProviderBinding("winget", ManifestResolver.PublicSourceId, proof.NativePackageId, "", app.Identity, app.Scope, app.Architecture, app.ProductCode, null) { InstalledVersion = app.InstalledVersion };
        row = AppStatusEvaluator.Evaluate(app, row.Catalog with { Confidence = MatchConfidence.High, Outcome = CheckOutcome.Success,
            Latest = new(ManifestResolver.PublicSourceId, proof.NativePackageId, "130.0", "", "unknown", "exe", null), Relation = VersionRelation.Greater,
            NativeBinding = native, DisplayLatest = observation, Observations = [observation, new(native, "130.0", VersionRelation.Greater, ObservationState.Fresh, row.Catalog.CheckedAt, null, null, null, "Synthetic native target")] }, DateTimeOffset.UtcNow);
        row=NativeScanFixture.Available(row); // Separate affirmative native scan beside the vendor reference.
        Assert.Equal("Update", Convert(row, "ApplyLabel")); Assert.Equal(Visibility.Visible, Convert(row, "ApplyVisible"));
        Assert.Equal(Visibility.Visible, Convert(row, "AvailableVisible")); Assert.Equal(Visibility.Visible, Convert(row, "NewerVisible"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "PageActionVisible"));
        Assert.Equal("Update", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Equal("Update", Convert(row, "Status"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "StatusNoApplyVisible"));
        Assert.Contains("Installed channel unknown; comparison unavailable", Convert(row, "VersionTip").ToString());
    }
    [Fact] public async Task ChangedOrConflictingWitnessCannotRetainReferenceClaimsOrPageAction()
    {
        var original = await Reference();
        foreach (var row in new[] { original with { Installed = original.Installed with { Publisher = "Other" } }, original with { Catalog = original.Catalog with { IdentityConflict = true }, Status = AppStatus.Ambiguous } })
        {
            Assert.Equal(Visibility.Collapsed, Convert(row, "PageActionVisible"));
            Assert.Equal(Visibility.Collapsed, Convert(row, "AvailableVisible"));
            Assert.DoesNotContain("reference", Convert(row, "Status").ToString());
        }
    }
    [Fact] public async Task ChangedComparableWitnessCannotRetainNewerArrowAndDetailsCallForRefresh()
    {
        var original = await Reference(true, "8.7"); var row = original with { Installed = original.Installed with { Publisher = "Other" } };
        Assert.False(RowPresentation.HasNewerObservation(row));
        Assert.Contains("binding changed. Select Check now", RowDetailsFormatter.Format(row));
        Assert.DoesNotContain("current check", RowDetailsFormatter.Format(row));
    }
    [Fact] public async Task StaleReferenceRequiresNewCheckAndOffersNoWebAction()
    {
        var original = await Reference(); var display = original.Catalog.DisplayLatest! with { State = ObservationState.Stale };
        var row = original with { IsStale = true, Catalog = original.Catalog with { DisplayLatest = display, Observations = [display] } };
        Assert.Equal("Check needed", Convert(row, "Status"));
        Assert.Equal(Visibility.Collapsed, Convert(row, "PageActionVisible"));
        Assert.Contains("Select Check now", RowDetailsFormatter.Format(row));
    }
    [Fact] public void WpfTemplateSeparatesReferenceNumberFromArrowAndMakesLimitsAccessible()
    {
        var root = FindRoot(); var document = XDocument.Load(Path.Combine(root, "src/Upracadabra.App/MainWindow.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var available = document.Descendants(wpf + "TextBlock").Single(x => x.Attribute("Text")?.Value.Contains("ConverterParameter=Available}") == true);
        Assert.Contains("ConverterParameter=AvailableVisible", available.Attribute("Visibility")!.Value);
        var rowStyle = document.Descendants(wpf + "Style").Single(x => x.Attribute("TargetType")?.Value == "DataGridRow");
        Assert.Contains(rowStyle.Elements(wpf + "Setter"), x => x.Attribute("Property")?.Value == "AutomationProperties.HelpText" && x.Attribute("Value")!.Value.Contains("Summary"));
    }
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository fixture source not found.");
    }
    private sealed class FixtureProvider(string id) : IReleaseMetadataProvider
    {
        public string ProviderId => id;
        public Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken token) =>
            Task.FromResult(new ReleaseObservation(binding, id == MozillaReleaseProvider.Id ? "141.0" : "9.0", VersionRelation.Unknown,
                ObservationState.Fresh, DateTimeOffset.UtcNow, null, null,
                DefaultMetadataProviders.Mappings.Single(x => x.PackageId == binding.PackageId).OfficialPage, "Synthetic reference"));
    }
}
