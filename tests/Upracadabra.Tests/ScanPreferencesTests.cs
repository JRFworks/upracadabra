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
