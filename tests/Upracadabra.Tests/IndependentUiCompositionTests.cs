using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Xunit;
using System.Globalization;
using System.Windows;
using System.Xml.Linq;

namespace Upracadabra.Tests;
public sealed class IndependentUiCompositionTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))) directory = directory.Parent;
        return directory!.FullName;
    }
    [Fact] public void ProductionInventoryRegistersReviewedMsiSourceAndCandidateVersion()
    {
        Assert.Contains("new MsiFamilyInventorySource()", File.ReadAllText(Path.Combine(Root(), "src/Upracadabra.App/App.xaml.cs")));
        var project = XDocument.Load(Path.Combine(Root(), "src/Upracadabra.App/Upracadabra.App.csproj"));
        var version = Assert.Single(project.Descendants("Version")).Value;
        Assert.Equal("0.3.55-preview", version);
        var number = version.Split('-')[0];
        foreach (var script in new[] { "Pack.ps1", "Pack-Store.ps1" })
            Assert.Contains($"$Version='{number}'", File.ReadAllText(Path.Combine(Root(), "scripts", script)));
    }
    [Fact] public void SortingHasNoActionsThatSwitchViewsOrChangeHowRecordsAreGrouped()
    {
        var document = XDocument.Load(Path.Combine(Root(), "src/Upracadabra.App/MainWindow.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var headers = document.Descendants(wpf + "Button")
            .Where(element => (string?)element.Attribute("Style") == "{StaticResource ColumnTitle}");
        Assert.Equal(new[] { "Name", "InstalledVersion", "AvailableVersion", "Status" },
            headers.Select(item => (string?)item.Attribute("Tag")));
        Assert.DoesNotContain("Publisher", Enum.GetNames<AppSortColumn>());
        Assert.DoesNotContain(document.Descendants(), e => (string?)e.Attribute(xaml + "Name") is "DetailsStrip" or "SortButton");
        var name = document.Descendants().Single(e => (string?)e.Attribute(xaml + "Name") == "AppName");
        Assert.Equal(wpf + "TextBlock", name.Name);
        Assert.Empty(name.Ancestors(wpf + "Button"));
        Assert.Null(name.Attribute("Cursor"));
        Assert.Null(name.Attribute("TextDecorations"));
    }

    [Fact] public void SkySpansTheClientAreaWhileTheListAndItsControlsShareOneFrame()
    {
        var document = XDocument.Load(Path.Combine(Root(), "src/Upracadabra.App/MainWindow.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => document.Descendants().Single(e => (string?)e.Attribute(xaml + "Name") == name);
        var sky = Named("NativeConstellation");
        Assert.Contains(Named("ParentSurface"), sky.Ancestors());
        Assert.DoesNotContain(sky.AncestorsAndSelf().TakeWhile(e => e != document.Root),
            e => e.Attribute("MaxWidth") != null || e.Attribute("Width") != null);
        var frame = Named("ContentFrame");
        Assert.DoesNotContain(frame, sky.Ancestors());
        foreach (var name in new[] { "Toolbar", "ApplicationsGrid", "ColumnTitles" })
            Assert.Contains(frame, Named(name).Ancestors());
    }

    [Fact] public void InventoryRowsAreCompactAndCanGrowForLongNames()
    {
        var document = XDocument.Load(Path.Combine(Root(), "src/Upracadabra.App/MainWindow.xaml"));
        var wpf = document.Root!.Name.Namespace;
        var grid = document.Descendants(wpf + "DataGrid").Single();
        Assert.Equal("True", (string?)grid.Attribute("EnableRowVirtualization"));
        Assert.Null(grid.Attribute("RowHeight"));
        var style = document.Descendants(wpf + "Style").Single(s => (string?)s.Attribute("TargetType") == "DataGridRow");
        var setters = style.Elements(wpf + "Setter").ToDictionary(s => (string)s.Attribute("Property")!);
        Assert.False(setters.ContainsKey("Height"));
        Assert.Equal("{DynamicResource InventoryRowHeight}", (string?)setters["MinHeight"].Attribute("Value"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var minimum = document.Descendants().Single(element => (string?)element.Attribute(xaml + "Key") == "InventoryRowHeight");
        Assert.InRange((double)minimum, 44, 60);
        var titles = grid.Descendants(wpf + "TextBlock").Where(t => ((string?)t.Attribute("Text"))?.Contains("ConverterParameter=Title}") == true);
        Assert.NotEmpty(titles);
        Assert.All(titles, title => Assert.Equal("Wrap", (string?)title.Attribute("TextWrapping")));
    }

    [Fact] public void ProviderFixtureHasExplicitLinkGuardAndIndependentProfile()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "src/Upracadabra.App/MainWindow.xaml.cs"));
        Assert.Contains("if(IsHarness||presentationOnly)return;", source);
        Assert.Contains("ProviderUiProfile", File.ReadAllText(Path.Combine(Root(), "tests/Diagnostics/App.Diagnostics.cs")));
    }
    [Fact] public void DiagnosticsProfileRetainsNativeChecksAndAddsGeneratedControlChecks()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "tests/Diagnostics/MainWindow.ProviderAcceptance.cs"));
        Assert.Contains("InertNativeOptionsDiagnostic.Run(rows, directory)", source);
        Assert.Contains("RunIndependentProviderUiDiagnosticAsync", source);
        var independent = File.ReadAllText(Path.Combine(Root(), "tests/Diagnostics/MainWindow.IndependentProviderAcceptance.cs"));
        Assert.Contains("AutomationProperties.GetHelpText", independent);
        Assert.Contains("independent-narrow", independent); Assert.Contains("independent-high-contrast", independent);
        Assert.Contains("independent-reduced-motion", independent); Assert.Contains("independent-ui-checks.json", independent);
        Assert.Contains("GetCellContent", independent);
        Assert.Contains("BindingOperations.GetBindingExpression", independent);
        Assert.Contains("TextBlock.TextProperty", independent);
        Assert.Contains("VisibleStatusTexts = statusTexts", independent);
        Assert.Contains("actual action has no duplicate caption; stale/failure remains visible", independent);
        Assert.Contains("independent-native-reference-narrow", independent);
        Assert.Contains("independent-native-reference-high-contrast", independent);
        Assert.Contains("independent-native-reference-reduced-motion", independent);
    }
    [Fact] public async Task IndependentFixtureIncludesUnmatchedComparableAndUnknownChannelProducts()
    {
        var rows = await IndependentProviderUiFixtures.CreateRowsAsync(); Assert.Equal(12, rows.Count);
        foreach (var package in new[] { "notepad-plus-plus/notepad-plus-plus", "firefox-esr" })
        {
            var row = rows.Take(4).Single(x => x.Catalog.Outcome == CheckOutcome.Unmatched && x.Catalog.DisplayLatest?.Binding.PackageId == package);
            Assert.Equal("Newer release", RowPresentation.Status(row, DateTimeOffset.UtcNow));
            Assert.True(RowPresentation.HasNewerObservation(row)); Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
            Assert.NotNull(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow));
        }
        foreach (var package in new[] { "firefox-stable", "keepassxreboot/keepassxc" })
        {
            var row = rows.First(x => x.Catalog.Outcome == CheckOutcome.Unmatched && x.Catalog.DisplayLatest?.Binding.PackageId == package);
            Assert.Equal(package == "firefox-stable" ? "Check Firefox" : "Version unverified", RowPresentation.Status(row, DateTimeOffset.UtcNow)); Assert.False(RowPresentation.HasNewerObservation(row));
            Assert.Equal(VersionRelation.Unknown, row.Catalog.DisplayLatest!.Relation); Assert.False(row.Catalog.DisplayLatest.Binding.ComparisonSupported);
        }
    }
    [Fact] public async Task FixtureIncludesFailureStaleChangedConflictsAndSeparateNativeAuthority()
    {
        var rows = await IndependentProviderUiFixtures.CreateRowsAsync();
        Assert.Contains(rows, x => x.Catalog.Outcome == CheckOutcome.Failed && x.Catalog.DisplayLatest is not null && ProviderPagePolicy.GetAction(x, DateTimeOffset.UtcNow) is not null);
        Assert.Contains(rows, x => x.IsStale && ProviderPagePolicy.GetAction(x, DateTimeOffset.UtcNow) is null);
        Assert.Contains(rows, x => x.Catalog.IdentityConflict && x.Status == AppStatus.Ambiguous);
        Assert.Contains(rows, x => x.Installed.ConflictingVersions && x.Installed.ObservedVersions.Contains(null));
        Assert.Contains(rows, x => x.Catalog.DisplayLatest is { } d && !d.Binding.Binds(x.Installed) && ProviderPagePolicy.GetAction(x, DateTimeOffset.UtcNow) is null);
        var native = Assert.Single(rows, x => AppUpdateEligibility.CanReview(x, DateTimeOffset.UtcNow));
        Assert.Equal("Update", RowPresentation.NativeActionLabel(native)); Assert.Equal("130.0", RowPresentation.AvailableVersion(native)); Assert.True(RowPresentation.HasNewerObservation(native));
        Assert.Equal("Reference: 141.0",RowPresentation.SecondaryVersion(native));
        Assert.All(rows, x => Assert.Null(x.Installed.Architecture));
    }
    [Fact] public async Task EveryReferenceFixturePreservesUncertaintyWithoutDuplicateCaption()
    {
        var cases = await IndependentProviderUiFixtures.CreateCasesAsync();
        var references = cases.Where(x => RowPresentation.IsIndependentReference(x.Row)).ToArray();
        Assert.Contains(references, x => x.Name == "native-target-vendor-reference");
        foreach (var item in references)
        {
            var row = item.Row; var converter = new RowConverter();
            var canAct = RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow) || AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow);
            Assert.DoesNotContain("reference", converter.Convert(row, typeof(string), "Status", CultureInfo.InvariantCulture).ToString());
            Assert.Equal(canAct && !row.IsStale && row.Status != AppStatus.CheckFailed ? Visibility.Collapsed : Visibility.Visible, converter.Convert(row, typeof(object), "StatusNoApplyVisible", CultureInfo.InvariantCulture));
            Assert.Equal(VersionRelation.Unknown, row.Catalog.DisplayLatest!.Relation);
            Assert.Equal(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow)?Visibility.Visible:Visibility.Collapsed, converter.Convert(row, typeof(object), "NewerVisible", CultureInfo.InvariantCulture));
        }
    }
}
