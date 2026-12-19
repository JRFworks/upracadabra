using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class MockupViewModelRegressionTests
{
 private static AppRow Row(string id)=>new(new(id,id,"Publisher","1.0","x64","user","",["Fixture"]){ProductCode=id,InstallerType="msi"},new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,id,"2.0","","x64","msi",null){Scope="user",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"Fixture"){ProductPage=new("https://example.test/product")},AppStatus.UpdateAvailable,false);
 private static AppSnapshot Snapshot(params AppRow[] rows)=>new(rows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true);
 private sealed class Inventory:IInventoryReader {public int Calls;public async Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;await Task.Delay(Timeout.Infinite,ct);return new([],[],DateTimeOffset.UtcNow);}}
 private sealed class Catalog:ICatalogResolver {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException();}
 [Fact]public void DetailsRequiresSelectionThatIsCurrentlyVisible()
 {var vm=new MainWindowViewModel(new(new Inventory(),new Catalog())){UpdatesOnly=false};var row=Row("A");vm.SetSnapshot(Snapshot(row));Assert.False(vm.HasVisibleSelection);vm.SelectedKey=MainWindowViewModel.RowKey(row);Assert.True(vm.HasVisibleSelection);vm.SearchText="no-match";Assert.False(vm.HasVisibleSelection);Assert.NotNull(vm.SelectedKey);vm.SearchText="";Assert.True(vm.HasVisibleSelection);vm.SelectedKey=null;Assert.False(vm.HasVisibleSelection);}
 [Fact]public void BatchExcludesBlockedUpdatesAndDisablesDuringAnotherOperation()
 {var vm=new MainWindowViewModel(new(new Inventory(),new Catalog()));vm.SetSnapshot(Snapshot(Row("A"),Row("B") with{IsStale=true}));Assert.Equal(2,vm.DetectedUpdates.Count);Assert.Empty(vm.AutomaticUpdateQueue);Assert.False(vm.CanStartBatch);vm.SetSnapshot(Snapshot(NativeScanFixture.Available(Row("A")),NativeScanFixture.Available(Row("B"))));Assert.True(vm.CanStartBatch);vm.SetAppUpdateBusy(true);Assert.False(vm.CanStartBatch);Assert.False(vm.CanApplyUpdate(Row("A")));vm.SetAppUpdateBusy(false);Assert.True(vm.CanStartBatch);}
 [Fact]public async Task RefreshDisablesProductLinksAndBatchWithoutDuplicatingInventory()
 {var inventory=new Inventory();var vm=new MainWindowViewModel(new(inventory,new Catalog()));var row=Row("A");vm.SetSnapshot(Snapshot(row));Assert.True(vm.TryGetProductPageUri(MainWindowViewModel.RowKey(row),out _));var refresh=vm.RefreshAsync();Assert.Same(refresh,vm.RefreshAsync());Assert.False(vm.CanStartBatch);Assert.False(vm.TryGetProductPageUri(MainWindowViewModel.RowKey(row),out _));vm.CancelRefresh();await refresh;Assert.InRange(inventory.Calls,0,1);Assert.False(vm.IsRefreshing);}
}
