using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;
using System.Xml.Linq;

namespace Upracadabra.Tests;
public sealed class OwnerPresentationRegressionTests
{
    [Theory]
    [InlineData(AppStatus.Unmatched)] [InlineData(AppStatus.UnknownVersion)] [InlineData(AppStatus.NoNewerCatalogVersion)]
    public void UnresolvedOrUnverifiedNoOfferDoesNotClaimEquality(AppStatus status)
    {
        var row = new AppRow(new("fixture", "Unknown app", "Publisher", null, null, "user", "", []),
            new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "No reliable comparison."), status, false);
        Assert.Equal(status switch {
            AppStatus.Unmatched => "No verified source", AppStatus.UnknownVersion => "Version unverified",
            _ => "No update found" }, RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.NotEqual("Up to date", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Contains("Unknown", RowPresentation.VersionTip(row));
    }
    [Fact] public void SelectionKeysRetainTwoRegistryViewsOfSameGuid()
    {
        var original = new InstalledApp("same-guid", "App", "Publisher", "1.0", null, "machine", "", [])
        { IdentityEvidence = [new("registry", "HKLM/Uninstall/same-guid", "App", "Publisher", "machine", "32", "1.0")] };
        var other = original with { IdentityEvidence = [original.IdentityEvidence[0] with { View = "64" }] };
        AppRow Row(InstalledApp app) => new(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, ""), AppStatus.Unmatched, false);
        Assert.NotEqual(MainWindowViewModel.RowKey(Row(original)), MainWindowViewModel.RowKey(Row(other)));
        Assert.Equal(InstalledInstanceKey.For(original), MainWindowViewModel.RowKey(Row(original)));
    }
    [Fact] public void RefreshKeyboardFocusDoesNotChangeMeasuredBorderThickness()
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var app = XDocument.Load(Path.Combine(Root(), "src/Upracadabra.App/App.xaml"));
        var buttons = app.Descendants(wpf + "Style").Single(x => x.Attribute("TargetType")?.Value == "Button");
        Assert.DoesNotContain(buttons.Descendants(wpf + "Trigger").Where(x => x.Attribute("Property")?.Value == "IsKeyboardFocused").Descendants(wpf + "Setter"), x => x.Attribute("Property")?.Value == "BorderThickness");
    }
    [Fact] public void ParentPresentProductionPathsDoNotOpenNativeDialogWindows()
    {
        foreach (var file in new[] { "MainWindow.xaml.cs", "MainWindow.AppUpdates.cs", "MainWindow.BatchUpdates.cs", "MainWindow.Updates.cs" })
        {
            var text = File.ReadAllText(Path.Combine(Root(), "src/Upracadabra.App", file));
            Assert.DoesNotContain("ShowDialog()", text); Assert.DoesNotContain("new AboutWindow", text); Assert.DoesNotContain("MessageBox.Show", text);
        }
    }
    private static string Root()
    { var path = new DirectoryInfo(AppContext.BaseDirectory); while(path is not null && !File.Exists(Path.Combine(path.FullName,"Directory.Build.props")))path=path.Parent; return path?.FullName ?? throw new InvalidOperationException("Project root unavailable."); }
}
