using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class RefreshPublicationTests
{
 [Fact]public async Task FreshVersionAndReviewCommandBecomeReadyInTheSamePublishedSnapshot()
 {
  var app=new InstalledApp("product:{11111111-2222-3333-4444-555555555555}:machine","Example tool","Publisher","1.0","x64","machine","",["fixture"]){ProductCode="{11111111-2222-3333-4444-555555555555}",InstallerType="msi"};
  var vm=new MainWindowViewModel(new RefreshCoordinator(new Inventory(app),new Resolver()));var publications=new List<bool>();
  vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.VisibleApps)&&vm.VisibleApps.FirstOrDefault() is {} row&&!row.IsStale&&row.Status==AppStatus.UpdateAvailable)publications.Add(!vm.IsRefreshing&&vm.CanApplyUpdate(row));};
  await vm.RefreshAsync();Assert.NotEmpty(publications);Assert.All(publications,Assert.True);
 }
 private sealed class Inventory(InstalledApp app):IInventoryReader{public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([app],[],DateTimeOffset.UtcNow));}
 private sealed class Resolver:ICatalogResolver{public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(new CatalogResult(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Example.Tool","2.0","","unknown","unknown",null),VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"){InstalledCopy=NativeScanFixture.Copy(app,new(ManifestResolver.PublicSourceId,"Example.Tool","2.0","","unknown","unknown",null))});}
 [Theory][InlineData(false)][InlineData(true)]
 public async Task PreparedPublicationRetainsOldSnapshotUntilExplicitCommitAndHonorsLateCancellation(bool cancel)
 {
  var row=BatchElevationTests.Review().Row;var coordinator=new RefreshCoordinator(new Inventory(row.Installed),new Resolver());var old=new AppSnapshot([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true);coordinator.RestoreSnapshot(old);
  using var cancellation=new CancellationTokenSource();var prepared=await coordinator.PrepareRefreshAsync(cancellation.Token);Assert.Same(old,coordinator.CommittedSnapshot);
  if(cancel){cancellation.Cancel();Assert.Throws<OperationCanceledException>(()=>coordinator.PublishPreparedSnapshot(prepared));Assert.Same(old,coordinator.CommittedSnapshot);}
  else{coordinator.PublishPreparedSnapshot(prepared);Assert.Same(prepared,coordinator.CommittedSnapshot);Assert.Throws<OperationCanceledException>(()=>coordinator.PublishPreparedSnapshot(prepared));}
 }
 [Fact]public async Task SupersededPreparedSnapshotCannotOverwriteLaterStandaloneRefresh()
 {
  var row=BatchElevationTests.Review().Row;var coordinator=new RefreshCoordinator(new Inventory(row.Installed),new Resolver());var prepared=await coordinator.PrepareRefreshAsync(default);Assert.Null(coordinator.CommittedSnapshot);
  var newer=await coordinator.RefreshAsync(default);Assert.Same(newer,coordinator.CommittedSnapshot);Assert.Throws<OperationCanceledException>(()=>coordinator.PublishPreparedSnapshot(prepared));Assert.Same(newer,coordinator.CommittedSnapshot);
 }}
