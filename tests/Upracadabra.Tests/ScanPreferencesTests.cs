using System.IO;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class ScanPreferencesTests : IInventoryReader, ICatalogResolver
{
    private int reads;
    public Task<InventorySnapshot> ReadAsync(CancellationToken token)
    {
        reads++;
        return Task.FromResult(new InventorySnapshot([], [], DateTimeOffset.UtcNow));
    }
    public Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken token) => throw new NotImplementedException();

    [Fact]
    public async Task NoStartupScanLabelsSavedAppsAndDoesNotCountYesterdayAsAnUpdate()
    {
        var directory = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            var cache = new SnapshotCache(directory.FullName);
            var then = DateTimeOffset.UtcNow.AddDays(-1);
            var app = new InstalledApp("demo", "Demo", "Publisher", "1", "x64", "user", "", ["fixture"]);
            var result = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null,
                VersionRelation.Unknown, then, "fixture");
            await cache.SaveAsync(new([new(app, result, AppStatus.UpdateAvailable, false)], [], then, then, true), default);
            MainWindowViewModel Start() => new(new RefreshCoordinator(this, this,
                preferences: new ScanPreferences(directory.FullName)), cache);
            await Start().SaveOptionsAsync(new(AtStartup: false));
            var saved = Start();
            await saved.InitializeAsync();
            Assert.Equal(0, reads);
            Assert.True(saved.AllApps);
            Assert.True(Assert.Single(saved.VisibleApps).IsStale);
            Assert.Empty(saved.DetectedUpdates);
            Assert.Equal("–", saved.UpdatesBadge);
            Assert.Contains("Saved", saved.AllAppsCaption);
            Assert.Equal("Saved apps 1", saved.AppsTabName);
            Assert.Equal("Updates, scan needed", saved.UpdatesTabName);
            var row = Assert.Single(saved.VisibleApps);
            saved.ReevaluateFreshness();
            Assert.Same(row, Assert.Single(saved.VisibleApps));
            Assert.True(saved.CanUseDetailsAction(row, AppDetailsAction.For(row, DateTimeOffset.UtcNow)));
            Assert.Empty(saved.AutomaticUpdateQueue);
            Assert.Contains("Saved", saved.InventorySummary);
            saved.UpdatesOnly = true;
            Assert.Contains("Check now", saved.EmptyMessage);
            await saved.SaveOptionsAsync(saved.Options with { AtStartup = true });
            Assert.Equal(0, reads);
            var automatic = Start();
            var changed = new HashSet<string?>();
            automatic.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            await automatic.InitializeAsync();
            Assert.Equal(1, reads);
            Assert.NotNull(automatic.LastTimings);
            Assert.Equal("0", automatic.UpdatesBadge);
            Assert.Equal("Updates 0", automatic.UpdatesTabName);
            Assert.Equal("All apps 0", automatic.AppsTabName);
            Assert.Contains(nameof(automatic.AppsTabName), changed);
            Assert.Contains(nameof(automatic.UpdatesTabName), changed);
            Assert.Contains(nameof(automatic.ShowingSavedList), changed);
            Assert.DoesNotContain("Saved", automatic.AllAppsCaption);
            Assert.DoesNotContain("Saved", automatic.InventorySummary);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task SettingsSurviveRestartAndStartupOffStillAllowsManualRefresh()
    {
        var directory = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            var first = new ScanPreferences(directory.FullName);
            Assert.True(first.Current.CheckStore && first.Current.AtStartup && first.Current.Animations);
            first.Save(new(false, false, false));
            var second = new ScanPreferences(directory.FullName);
            Assert.Equal(first.Current, second.Current);
            var vm = new MainWindowViewModel(new RefreshCoordinator(this, this, preferences: second));
            await vm.InitializeAsync();
            Assert.Equal(0, reads);
            Assert.Null(vm.LastTimings);
            await vm.RefreshAsync();
            Assert.Equal(1, reads);
            Assert.NotNull(vm.LastTimings);
            Assert.True(vm.LastTimings.Inventory >= TimeSpan.Zero);
            Assert.False(vm.Options.CheckStore);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ExistingPreferencesKeepPublisherChecksAndNewChoicePersistsIndependently()
    {
        var directory = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "scan-settings.json"),
                """{"CheckStore":false,"AtStartup":true,"Animations":false}""");
            var prefs = new ScanPreferences(directory.FullName);
            Assert.Equal(new ScanOptions(false, true, false, true), prefs.Current);
            prefs.Save(prefs.Current with { CheckPublishers = false, CheckStore = true });
            Assert.Equal(new ScanOptions(true, true, false, false), new ScanPreferences(directory.FullName).Current);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{}")]
    [InlineData("{\"AtStartup\":true}")]
    public void BrokenSettingsCannotStartAnUnexpectedCheck(string json)
    {
        var directory = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "scan-settings.json"), json);
            var prefs = new ScanPreferences(directory.FullName);
            Assert.False(prefs.Current.CheckStore);
            Assert.False(prefs.Current.CheckPublishers);
            Assert.False(prefs.Current.AtStartup);
            prefs.Save(new());
            Assert.True(new ScanPreferences(directory.FullName).Current.CheckStore);
        }
        finally { directory.Delete(true); }
    }
}
