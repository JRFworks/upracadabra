using System.IO;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class ScanPreferencesTests : IInventoryReader, ICatalogResolver
{
    private int reads;
    private void WithSettings(Action<MainWindowViewModel, DirectoryInfo> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var folder = Directory.CreateTempSubdirectory("upr-settings-");
                var prefs = new ScanPreferences(folder.FullName);
                var vm = new MainWindowViewModel(new RefreshCoordinator(this, this, preferences: prefs));
                try { test(vm, folder); }
                finally { folder.Delete(true); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void ExistingSettingsKeepConfirmationOn() => WithSettings((vm, folder) =>
    {
        File.WriteAllText(Path.Combine(folder.FullName, "scan-settings.json"),
            """{"AtStartup":false,"CheckStore":true,"Animations":true,"DarkMode":true}""");
        var saved = new ScanPreferences(folder.FullName).Current;
        Assert.Equal(new ScanOptions(AtStartup: false, DarkMode: true), saved);
        Assert.True(saved.ConfirmIndividualUpdates);
    });

    [Fact]
    public void BriefReaderDoesNotLoseTheNextToggleAndLongLocksKeepTheLastSavedChoice() => WithSettings((vm, folder) =>
    {
        var panel = ModalContent.Settings(vm, allowsMotion: true);
        var switches = panel.Body.Children.OfType<CheckBox>().ToArray();
        var alert = Assert.Single(panel.Body.Children.OfType<TextBlock>());
        switches[0].IsChecked = false;
        var file = Path.Combine(folder.FullName, "scan-settings.json");
        using (var held = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var ready = new ManualResetEventSlim())
        {
            var reader = new Thread(() => { ready.Set(); Thread.Sleep(10); held.Dispose(); });
            reader.Start();
            ready.Wait();
            try { switches[1].IsChecked = false; }
            finally { reader.Join(); }
        }
        var expected = new ScanOptions(AtStartup: false, CheckStore: false);
        Assert.Equal(expected, new ScanPreferences(folder.FullName).Current);
        Assert.Equal(expected, vm.Options);
        Assert.Equal(Visibility.Collapsed, alert.Visibility);

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            switches[3].IsChecked = false;
        Assert.True(switches[3].IsChecked);
        Assert.Equal(Visibility.Visible, alert.Visibility);
        Assert.Equal(expected, vm.Options);
        Assert.Equal(expected, new ScanPreferences(folder.FullName).Current);
        Assert.Empty(folder.GetFiles("*.tmp"));
    });

    [Fact]
    public void StartupStoreAndMotionAreSavedBeforeDismissal() => WithSettings((vm, folder) =>
    {
        var panel = ModalContent.Settings(vm, allowsMotion: true);
        var switches = panel.Body.Children.OfType<CheckBox>().ToArray();
        Assert.Equal(new[] { "Scan when Upracadabra opens", "Check the Microsoft Store", "Confirm individual updates", "Play animations", "Dark mode" }, switches.Select(s => s.Content.ToString()));
        Assert.All(switches.Take(4), s => Assert.True(s.IsChecked));
        switches[2].IsChecked = false;
        Assert.False(vm.Options.ConfirmIndividualUpdates);
        Assert.Equal(new ScanOptions(ConfirmIndividualUpdates: false), new ScanPreferences(folder.FullName).Current);
        Assert.False(ModalContent.Settings(vm, true).Body.Children.OfType<CheckBox>().ElementAt(2).IsChecked);
        switches[2].IsChecked = true;
        Assert.True(new ScanPreferences(folder.FullName).Current.ConfirmIndividualUpdates);
        Assert.False(switches[4].IsChecked);
        switches[4].IsChecked = true;
        Assert.Equal(new ScanOptions(DarkMode: true), new ScanPreferences(folder.FullName).Current);
        switches[4].IsChecked = false;
        Assert.DoesNotContain(panel.Body.Children.OfType<TextBlock>(), b => b.Visibility == Visibility.Visible);
        Assert.Equal("Close", panel.CancelButton.Content);
        Assert.Equal(Visibility.Collapsed, panel.ConfirmButton.Visibility);
        Assert.True(panel.DismissOnBackdrop);
        Assert.True(ModalContent.Error("test").DismissOnBackdrop);
        panel.Measure(new Size(410, 600));
        panel.Arrange(new Rect(0, 0, 410, panel.DesiredSize.Height));
        var center = panel.CancelButton.TranslatePoint(new Point(panel.CancelButton.ActualWidth / 2, 0), panel);
        Assert.InRange(center.X, 204, 206);

        switches[0].IsChecked = false;
        Assert.Equal(new ScanOptions(AtStartup: false), new ScanPreferences(folder.FullName).Current);
        switches[1].IsChecked = false;
        Assert.Equal(new ScanOptions(AtStartup: false, CheckStore: false), new ScanPreferences(folder.FullName).Current);
        switches[1].IsChecked = true;
        switches[3].IsChecked = false;
        Assert.Equal(new ScanOptions(AtStartup: false, Animations: false), vm.Options);
        switches[0].IsChecked = true;
        Assert.Equal(new ScanOptions(Animations: false), new ScanPreferences(folder.FullName).Current);
        var reduced = ModalContent.Settings(vm, allowsMotion: false);
        Assert.False(reduced.Body.Children.OfType<CheckBox>().ElementAt(3).IsEnabled);
        Assert.Equal(0, reads);
    });

    [Fact]
    public void WriteFailureRestoresTheSwitchAndDoesNotChangeOtherPreferences() => WithSettings((vm, folder) =>
    {
        var panel = ModalContent.Settings(vm, allowsMotion: true);
        var startup = panel.Body.Children.OfType<CheckBox>().First();
        var error = Assert.Single(panel.Body.Children.OfType<TextBlock>());
        var blocked = Directory.CreateDirectory(Path.Combine(folder.FullName, "scan-settings.json"));
        startup.IsChecked = false;
        Assert.True(startup.IsChecked);
        Assert.Equal(new ScanOptions(), vm.Options);
        Assert.Equal(Visibility.Visible, error.Visibility);
        blocked.Delete();
        startup.IsChecked = false;
        Assert.False(startup.IsChecked);
        Assert.Equal(Visibility.Collapsed, error.Visibility);
        Assert.False(new ScanPreferences(folder.FullName).Current.AtStartup);
    });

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
            Assert.True(Start().TrySaveOptions(new(AtStartup: false)));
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
            Assert.Single(saved.GridRows);
            Assert.Empty(saved.Plan.Eligible);
            Assert.Empty(saved.ResolvePlan(saved.Plan));
            Assert.Contains("Saved", saved.InventorySummary);
            saved.UpdatesOnly = true;
            Assert.Contains("Check now", saved.EmptyMessage);
            Assert.True(saved.TrySaveOptions(saved.Options with { AtStartup = true }));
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
            Assert.Equal(new ScanOptions(), first.Current);
            first.Save(new(AtStartup: false, Animations: false));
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
            Assert.False(vm.Options.AtStartup);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ExistingStoreOptOutSurvivesUpgradeAndOtherSettingsChanges()
    {
        var directory = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "scan-settings.json"),
                """{"CheckStore":false,"AtStartup":true,"Animations":false}""");
            var prefs = new ScanPreferences(directory.FullName);
            Assert.Equal(new ScanOptions(Animations: false, CheckStore: false), prefs.Current);
            prefs.Save(prefs.Current with { Animations = true });
            Assert.Equal(new ScanOptions(CheckStore: false), new ScanPreferences(directory.FullName).Current);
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
            Assert.False(prefs.Current.AtStartup);
            prefs.Save(new());
            Assert.Equal(new ScanOptions(), new ScanPreferences(directory.FullName).Current);
        }
        finally { directory.Delete(true); }
    }
}
