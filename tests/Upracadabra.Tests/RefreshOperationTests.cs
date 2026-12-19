using Upracadabra.Core.AppUpdates;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class RefreshOperationTests
{
 private sealed class Dependency:IDependencyReconciliation
 {
  public readonly TaskCompletionSource<DependencyReconciliationState> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public CancellationToken Token;
  public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct){Token=ct;return Result.Task;}
 }
 private sealed class Inventory:IInventoryReader
 {
  public int Calls;
  public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;return Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow));}
 }
 private sealed class Resolver:ICatalogResolver {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException();}
 [Fact]public async Task CancelDuringPreflightCancelsOnlyWaiterAndNeverEntersInventory()
 {
  var dependency=new Dependency();var inventory=new Inventory();var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:dependency);
  var shared=vm.CheckDependencyAsync();var refresh=vm.RefreshAsync();vm.CancelRefresh();vm.CancelRefresh();
  dependency.Result.SetResult(new(false,"Ready",[]));await shared;await refresh;
  Assert.False(dependency.Token.IsCancellationRequested);Assert.Equal(0,inventory.Calls);
  Assert.Contains("cancelled",vm.RefreshMessage,StringComparison.OrdinalIgnoreCase);vm.StopDependencyChecks();
 }
 [Fact]public async Task PresentationOwnsPreflightAndEndsAfterTerminalPublication()
 {
  var dependency=new Dependency();var inventory=new Inventory();var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:dependency);
  var active=typeof(MainWindowViewModel).GetProperty("RefreshOperationActive");
  var refresh=vm.RefreshAsync();var ownsPreflight=active?.GetValue(vm) as bool?;
  dependency.Result.SetResult(new(false,"Ready",[]));await refresh;
  Assert.True(ownsPreflight==true,"A refresh operation must own its dependency preflight, before IsRefreshing begins.");
  Assert.False((bool)active!.GetValue(vm)!);vm.StopDependencyChecks();
 }

 [Fact]public async Task RetryGapRetainsOneLifetimeAndCancelStopsFurtherScans()
 {
  var row=BatchElevationTests.Review().Row;Assert.True(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));var calls=0;var delayEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var inventory=new DelegateInventory(_=>{calls++;return Task.FromResult(new InventorySnapshot([row.Installed],[],DateTimeOffset.UtcNow));});
  var coordinator=new RefreshCoordinator(inventory,new SameResolver(row.Catalog));
  var vm=new MainWindowViewModel(coordinator,reconciliationDelay:async(_,token)=>{delayEntered.TrySetResult();await Task.Delay(Timeout.Infinite,token);});
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
  var starts=0;var ends=0;vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.RefreshOperationActive)){if(vm.RefreshOperationActive)starts++;else ends++;}};
  var result=new AppUpdateResult(true,"Synthetic complete","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
  var run=vm.RefreshAfterCompletedUpdatesAsync(new([new(row,BatchItemDisposition.Updated,result.Message,result)],1,false));
  await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
  Assert.True(vm.RefreshOperationActive);Assert.False(vm.IsRefreshing);Assert.Equal("Checking updated installations...",vm.RefreshPhaseMessage);
  Assert.False(vm.CanApplyUpdate(row));Assert.Null(vm.TryBeginUpdateCommand());Assert.DoesNotContain(vm.CoverageWarnings,x=>x.Contains("Checking fresh"));
  var committed=coordinator.CommittedSnapshot;var checkedAt=vm.LastCheckedAt;
  vm.CancelRefresh();vm.CancelRefresh();await run;
  Assert.Equal("Refresh cancelled",vm.RefreshMessage);Assert.False(vm.CanApplyUpdate(row));Assert.Same(committed,coordinator.CommittedSnapshot);Assert.Equal(checkedAt,vm.LastCheckedAt);Assert.Equal(1,calls);Assert.Equal(1,starts);Assert.Equal(1,ends);Assert.True(vm.IsCompletionPending(row));Assert.False(vm.RefreshOperationActive);vm.StopDependencyChecks();
 }
 [Fact]public async Task CancelledPreflightCannotReopenFromLateActivation()
 {
  var row=DependencyUpdateFlowTests.Review().Row;var dependency=new Dependency();var inventory=new Inventory();var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:dependency);
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
  var shared=vm.CheckDependencyAsync();var refresh=vm.RefreshAsync();vm.CancelRefresh();await refresh;
  dependency.Result.SetResult(new(false,"Activated",[new(Guid.NewGuid(),UpdatePlanningRequest.Fingerprint(row.Installed),"1.29.380","1.29.380.0")]));
  await shared;await vm.ActivationRefreshTask;
  Assert.Equal(0,inventory.Calls);Assert.False(vm.RefreshOperationActive);Assert.False(vm.CanApplyUpdate(row));vm.StopDependencyChecks();
 }
 [Fact]public async Task CacheCommitKeepsPresentationAndDisablesMeaninglessCancellation()
 {
  var root=Path.Combine(Path.GetTempPath(),"upracadabra-task10-"+Guid.NewGuid().ToString("N"));var cache=new SnapshotCache(root);
  var gate=(SemaphoreSlim)typeof(SnapshotCache).GetField("writes",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(cache)!;
  await gate.WaitAsync();var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var vm=new MainWindowViewModel(new RefreshCoordinator(new Inventory(),new Resolver()),cache);
  vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.RefreshPhaseMessage)&&vm.RefreshPhaseMessage=="Updating the application list...")reached.TrySetResult();};
  var refresh=vm.RefreshAsync();await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
  Assert.True(vm.RefreshOperationActive);Assert.False(vm.CanCancelRefresh);vm.CancelRefresh();Assert.Equal("Updating the application list...",vm.RefreshPhaseMessage);
  gate.Release();await refresh;Assert.False(vm.RefreshOperationActive);Assert.Equal("Refresh complete",vm.RefreshMessage);Assert.True(File.Exists(Path.Combine(root,"snapshot.json")));vm.StopDependencyChecks();
 }
 [Fact]public async Task WaitingForInstallerDoesNotOpenRefreshPresentation()
 {
  var vm=new MainWindowViewModel(new RefreshCoordinator(new Inventory(),new Resolver()));vm.SetAppUpdateBusy(true);await vm.RefreshAsync();Assert.False(vm.RefreshOperationActive);vm.SetAppUpdateBusy(false);vm.StopDependencyChecks();
 }
 private sealed class DelegateInventory(Func<CancellationToken,Task<InventorySnapshot>> read):IInventoryReader {public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>read(ct);}
 private sealed class SameResolver(CatalogResult catalog):ICatalogResolver {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog with{CheckedAt=DateTimeOffset.UtcNow});}

 [Theory][InlineData("failure")][InlineData("partial")][InlineData("offline")][InlineData("cache")]
 public async Task TerminalLimitsCloseTheSessionAndRetainTruthfulAttention(string kind)
 {
  var row=DependencyUpdateFlowTests.Review().Row;
  var inventory=new DelegateInventory(_=>kind=="failure"?Task.FromException<InventorySnapshot>(new IOException("synthetic provider failure")):Task.FromResult(new InventorySnapshot([row.Installed],kind=="partial"?["Synthetic partial inventory"]:[],DateTimeOffset.UtcNow)));
  var root=Path.Combine(Path.GetTempPath(),"upracadabra-task10-failure-"+Guid.NewGuid().ToString("N"));
  if(kind=="cache")File.WriteAllText(root,"An inert file deliberately prevents a cache directory.");
  var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new SameResolver(row.Catalog),refreshCatalog:kind=="offline"?_=>Task.FromException(new IOException("Synthetic offline")):null),kind=="cache"?new SnapshotCache(root):null);
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await vm.RefreshAsync();
  Assert.False(vm.RefreshOperationActive);Assert.False(vm.IsRefreshing);Assert.NotEmpty(vm.CoverageWarnings);Assert.DoesNotContain(vm.CoverageWarnings,x=>x.Contains("Checking fresh"));
  if(kind=="cache")Assert.Contains("could not be saved",vm.RefreshMessage);vm.StopDependencyChecks();
 }
}
