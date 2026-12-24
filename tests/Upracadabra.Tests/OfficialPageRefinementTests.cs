using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class OfficialPageRefinementTests
{
    private static AppRow Row(DownloadKind kind, string uri) => new(new("a", "App", "Vendor", "1.0", "x64", "user", "", ["fixture"]),
        new(MatchConfidence.High, CheckOutcome.Success, new(ManifestResolver.PublicSourceId, "Vendor.App", "2.0", "", "x64", "exe", null), VersionRelation.Greater, DateTimeOffset.UtcNow, "Exact identity")
        { Link = new(kind, new(uri), "Catalog official page") }, AppStatus.UpdateAvailable, false);
    private static MainWindowViewModel Vm => new(new RefreshCoordinator(new Inventory(), new Resolver()));
    private static void Seed(MainWindowViewModel vm, params AppRow[] rows) => vm.SetSnapshot(new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));

    [Fact] public void LegacyCachedInstallerLinkCannotBeActivated()
    {
        var vm=Vm; var row=Row(DownloadKind.Installer,"https://vendor.example/app.exe"); Seed(vm,row);
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out var uri)); Assert.Null(uri);
    }
    [Theory]
    [InlineData("https://vendor.example/app.msi")]
    [InlineData("https://vendor.example/app.zip")]
    [InlineData("https://github.com/vendor/app/releases/download/v2/app.exe")]
    [InlineData("https://vendor.example/download?file=app.exe")]
    [InlineData("https://vendor.example/app.cab")]
    [InlineData("https://vendor.example/app.msu")]
    [InlineData("https://vendor.example/app.tgz")]
    [InlineData("https://vendor.example/app.tar.xz")]
    [InlineData("https://vendor.example/acquire?%74oken=fixture")]
    [InlineData("https://github.com/vendor/app/releases/latest/download/asset")]
    public void InstallerUriMislabelledAsOfficialPageCannotBeActivated(string destination)
    {
        var vm=Vm; var row=Row(DownloadKind.OfficialPage,destination); Seed(vm,row);
        Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out _));
    }
    [Fact] public void OfficialPageCanOpenWithoutSelectingAnInstallerArchitecture()
    {
        var vm=Vm; var row=Row(DownloadKind.OfficialPage,"https://vendor.example/downloads/") with { Installed=Row(DownloadKind.OfficialPage,"https://vendor.example/downloads/").Installed with { Architecture=null } }; Seed(vm,row);
        Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out var uri)); Assert.Equal("/downloads/",uri!.AbsolutePath);
    }
    [Fact] public void UpdatesIsDefaultAndAllAppsExposesUnmatchedRecords()
    {
        var vm=Vm; var update=Row(DownloadKind.OfficialPage,"https://vendor.example/downloads/"); var unmatched=update with { Installed=update.Installed with { Identity="unmatched",Name="Unmatched" },Status=AppStatus.Unmatched }; Seed(vm,update,unmatched);
        Assert.True(vm.UpdatesOnly); Assert.Single(vm.VisibleApps); Assert.Equal(1,vm.UnresolvedCount);
        vm.UpdatesOnly=false; Assert.Single(vm.VisibleApps);
        vm.ShowAdditionalApps=true; Assert.Equal(2,vm.VisibleApps.Count);
    }
    private sealed class Inventory:IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow)); }
    private sealed class Resolver:ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException("Local view actions cannot fetch metadata."); }
}
