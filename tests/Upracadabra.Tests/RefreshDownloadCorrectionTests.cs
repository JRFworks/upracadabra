using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class RefreshDownloadCorrectionTests
{
 private sealed class Inventory(Func<CancellationToken,Task<InventorySnapshot>> read):IInventoryReader { public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>read(ct); }
 private sealed class Resolver(CatalogResult catalog):ICatalogResolver { public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog); }
 private sealed class Clock(DateTimeOffset now):TimeProvider {public DateTimeOffset Now=now;public override DateTimeOffset GetUtcNow()=>Now;}
 private static MainWindowViewModel Model(params AppRow[] rows) {var row=rows.FirstOrDefault()??BatchElevationTests.Review().Row;var vm=new MainWindowViewModel(new(new Inventory(_=>Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow))),new Resolver(row.Catalog)));vm.SetSnapshot(new(rows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));return vm;}
 private static IReadOnlyList<AppRow> Queue(MainWindowViewModel vm) => vm.AutomaticUpdateQueue;
 [Theory][InlineData(false)][InlineData(true)]
 public async Task CancellationRetainsRowsProjectionAndTimestampWithoutReenablingExpiredActions(bool expire)
 {
  var a=BatchElevationTests.Review("Fixture.A").Row;var b=BatchElevationTests.Review("Fixture.B").Row;var now=DateTimeOffset.UtcNow;var clock=new Clock(now);
  var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var held=new TaskCompletionSource<InventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
  var vm=new MainWindowViewModel(new(new Inventory(_=>{entered.TrySetResult();return held.Task;}),new Resolver(a.Catalog)),timeProvider:clock){UpdatesOnly=true,SearchText="Fixture"};
  vm.SetSnapshot(new([a,b],[],now,now,true));vm.SetSort(AppSortColumn.Name,true);vm.SelectedKey=MainWindowViewModel.RowKey(a);var retained=vm.VisibleApps.ToArray();
  var refresh=vm.RefreshAsync();await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Equal(retained,vm.VisibleApps);Assert.False(vm.CanApplyUpdate(a));
  if(expire)clock.Now=now.AddDays(2);vm.CancelRefresh();vm.CancelRefresh();await refresh.WaitAsync(TimeSpan.FromSeconds(5));
  Assert.Equal(now,vm.LastCheckedAt);Assert.Equal("Fixture",vm.SearchText);Assert.True(vm.UpdatesOnly);Assert.Equal(MainWindowViewModel.RowKey(a),vm.SelectedKey);
  Assert.Equal("Refresh cancelled",vm.RefreshMessage);if(!expire)Assert.Equal(retained,vm.VisibleApps);Assert.Equal(!expire,vm.CanApplyUpdate(a));
  held.SetResult(new([],[],now));vm.StopDependencyChecks();
 }
 [Theory][InlineData("inventory")][InlineData("catalog")][InlineData("comparison")]
 public async Task NoncooperativeCancelledStageCannotPublishCoordinatorOrCache(string stage)
 {
  var row=BatchElevationTests.Review().Row;var now=DateTimeOffset.UtcNow;var old=new AppSnapshot([row],[],now,now,true);
  var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var released=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var returned=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  async Task Hold(){entered.TrySetResult();await released.Task;returned.TrySetResult();}
  var inventory=new Inventory(async _=>{if(stage=="inventory")await Hold();return new([row.Installed],[],now);});
  var resolver=new HoldingResolver(row.Catalog,stage=="comparison"?Hold:()=>Task.CompletedTask);
  var coordinator=new RefreshCoordinator(inventory,resolver,refreshCatalog:async _=>{if(stage=="catalog")await Hold();});coordinator.RestoreSnapshot(old);
  var root=Path.Combine(Path.GetTempPath(),"upracadabra-corrections-"+Guid.NewGuid().ToString("N"));var cache=new SnapshotCache(root);await cache.SaveAsync(old,default);var before=await File.ReadAllBytesAsync(Path.Combine(root,"snapshot.json"));
  var vm=new MainWindowViewModel(coordinator,cache);vm.SetSnapshot(old);var refresh=vm.RefreshAsync();await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));vm.CancelRefresh();await refresh.WaitAsync(TimeSpan.FromSeconds(5));released.SetResult();await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
  Assert.Same(old,coordinator.CommittedSnapshot);Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(root,"snapshot.json")));Assert.Equal(now,vm.LastCheckedAt);Assert.True(vm.CanApplyUpdate(row));vm.StopDependencyChecks();
 }
 private sealed class HoldingResolver(CatalogResult catalog,Func<Task> hold):ICatalogResolver {public async Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct){await hold();return catalog;}}
 [Fact]public async Task FirstScanCancelHasRetryStateAndRepeatedRealRetriesComplete()
 {
  var row=BatchElevationTests.Review().Row;var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
  var inventory=new Inventory(async ct=>{calls++;entered.TrySetResult();if(calls<3)await Task.Delay(Timeout.Infinite,ct);return new([row.Installed],[],DateTimeOffset.UtcNow);});var vm=new MainWindowViewModel(new(inventory,new Resolver(row.Catalog)));
  for(var i=0;i<2;i++){entered=new(TaskCreationOptions.RunContinuationsAsynchronously);var run=vm.RefreshAsync();await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));vm.CancelRefresh();await run;Assert.Equal("Scan cancelled",vm.EmptyMessage);Assert.Null(vm.LastCheckedAt);}
  await vm.RefreshAsync();Assert.Equal(3,calls);Assert.Equal("Refresh complete",vm.RefreshMessage);Assert.Equal(1,vm.TotalCount);vm.StopDependencyChecks();
 }
 [Theory][InlineData(0,false)][InlineData(1,false)][InlineData(2,true)]
 public void BatchQueueCountsOnlyEligibleRowsAndDoesNotFollowSearch(int count,bool canStart)
 {
  var rows=Enumerable.Range(0,count).Select(i=>BatchElevationTests.Review("Fixture."+i).Row).ToList();var page=BatchElevationTests.Review("Fixture.Page").Row;page=page with{Catalog=page.Catalog with{InstalledCopy=null}};rows.Add(page);
  var vm=Model(rows.ToArray());Assert.Equal(count,Queue(vm).Count);Assert.Equal(canStart,vm.CanStartBatch);vm.SearchText="no match";vm.UpdatesOnly=false;Assert.Empty(vm.VisibleApps);Assert.Equal(count,Queue(vm).Count);Assert.Equal(canStart,vm.CanStartBatch);
  vm.SetAppUpdateBusy(true);Assert.False(vm.CanStartBatch);vm.SetAppUpdateBusy(false);vm.SetOwnUpdateBusy(true);Assert.False(vm.CanStartBatch);vm.StopDependencyChecks();
 }
 [Theory][InlineData("false","WinGet does not offer an automatic update for this installation.")][InlineData("unknown","WinGet could not confirm whether this installation has an automatic update.")][InlineData("failed","The installed update check failed. Select Check now to try again.")][InlineData("copy","The catalog result belongs to a different installed copy.")][InlineData("channel","The installed and catalog channels do not match.")][InlineData("stale","This update information has expired. Select Check now.")][InlineData("eligible","An automatic update is available for this installation.")]
 public void FriendlyReasonLeadsDetailsAndVersionHelpWithoutInventingMigration(string kind,string reason)
 {
  var row=BatchElevationTests.Review().Row;var copy=row.Catalog.InstalledCopy!;
  row=kind switch{
   "false"=>row with{Catalog=row.Catalog with{InstalledCopy=copy with{UpdateAssessment=copy.UpdateAssessment! with{IsUpdateAvailable=false}}}},
   "unknown"=>row with{Catalog=row.Catalog with{InstalledCopy=copy with{UpdateAssessment=copy.UpdateAssessment! with{IsUpdateAvailable=null}}}},
   "failed"=>row with{Catalog=row.Catalog with{InstalledCopy=copy with{State=InstalledCopyState.Failed}}},
   "copy"=>row with{Catalog=row.Catalog with{InstalledCopy=copy with{State=InstalledCopyState.DifferentCopy}}},
   "channel"=>row with{Installed=row.Installed with{Channel="beta"}},"stale"=>row with{IsStale=true,Catalog=row.Catalog with{CheckedAt=DateTimeOffset.UtcNow.AddHours(-25)}},_=>row};
  var details=RowDetailsFormatter.Format(row);Assert.StartsWith(reason+"\n",details);Assert.StartsWith(reason+"\n",RowPresentation.VersionTip(row));Assert.DoesNotContain("migration",details,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("manual installation is safe",details,StringComparison.OrdinalIgnoreCase);
 }
 [Fact]public void DownloadLabelRetainsExplicitBrowserSemantics()
 {var row=BatchElevationTests.Review().Row;Assert.Equal("Release page",RowPresentation.PageActionLabel(row));Assert.Contains("browser",RowPresentation.PageActionName(row),StringComparison.OrdinalIgnoreCase);}
 [Fact]public async Task EmptySuccessfulSnapshotIsRetainedRatherThanTreatedAsCancelledFirstScan()
 {
  var row=BatchElevationTests.Review().Row;var vm=new MainWindowViewModel(new(new Inventory(ct=>Task.Delay(Timeout.Infinite,ct).ContinueWith<InventorySnapshot>(_=>throw new OperationCanceledException(ct),ct)),new Resolver(row.Catalog)));var now=DateTimeOffset.UtcNow;
  vm.SetSnapshot(new([],[],now,now,true));var run=vm.RefreshAsync();vm.CancelRefresh();await run;
  Assert.Equal("Refresh cancelled",vm.RefreshMessage);Assert.False(vm.CanRetryScan);Assert.Equal(now,vm.LastCheckedAt);Assert.NotEqual("Scan cancelled",vm.EmptyMessage);vm.StopDependencyChecks();
 }
 private sealed class PausedDependency:IDependencyReconciliation {public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct)=>Task.FromResult(new DependencyReconciliationState(true,"Paused",[]));}
 [Fact]public async Task AutomaticQueueExcludesExpiredAndPausedNativeRows()
 {
  var a=BatchElevationTests.Review("Fixture.A").Row;var b=BatchElevationTests.Review("Fixture.B").Row;var clock=new Clock(DateTimeOffset.UtcNow);
  var vm=new MainWindowViewModel(new(new Inventory(_=>Task.FromResult(new InventorySnapshot([],[],clock.Now))),new Resolver(a.Catalog)),timeProvider:clock,dependency:new PausedDependency());
  vm.SetSnapshot(new([a,b],[],clock.Now,clock.Now,true));Assert.Equal(2,vm.AutomaticUpdateCount);clock.Now=clock.Now.AddDays(2);Assert.Empty(vm.AutomaticUpdateQueue);Assert.False(vm.CanStartBatch);
  clock.Now=DateTimeOffset.UtcNow;Assert.Equal(2,vm.AutomaticUpdateCount);await vm.CheckDependencyAsync();Assert.Empty(vm.AutomaticUpdateQueue);Assert.False(vm.CanStartBatch);vm.StopDependencyChecks();
 }
 [Fact]public void DownloadKeepsVerifiedDestinationAndRejectsDirectInstaller()
 {
  var row=OwnerOutcomeFixtures.WrongCopy();var vm=Model(row);Assert.Equal("Release page",RowPresentation.PageActionLabel(row));Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out var uri));Assert.Equal("https://dotnet.microsoft.com/en-us/download/dotnet/8.0",uri!.AbsoluteUri);
  row=row with{Catalog=row.Catalog with{Observations=[],OfficialPageActions=[],DisplayLatest=null,Link=new(DownloadKind.OfficialPage,new("https://vendor.example/setup.exe"),"Invalid direct installer")}};vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));Assert.False(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out _));vm.StopDependencyChecks();
 } private sealed class HeldContext:SynchronizationContext
 {
  public readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback,object? State)> Pending=new();
  public override void Post(SendOrPostCallback callback,object? state)=>Pending.Enqueue((callback,state));
  public void Drain(){while(Pending.TryDequeue(out var work))work.Callback(work.State);}
 }
 [Fact]public async Task CancelBetweenCoordinatorCompletionAndUiPublicationKeepsAllRetainedState()
 {
  var row=BatchElevationTests.Review().Row;var now=DateTimeOffset.UtcNow;var old=new AppSnapshot([row],[],now,now,true);
  var coordinator=new RefreshCoordinator(new Inventory(_=>Task.FromResult(new InventorySnapshot([],[],now))),new Resolver(row.Catalog),refreshCatalog:_=>Task.CompletedTask);coordinator.RestoreSnapshot(old);
  var root=Path.Combine(Path.GetTempPath(),"upracadabra-handoff-"+Guid.NewGuid().ToString("N"));var cache=new SnapshotCache(root);await cache.SaveAsync(old,default);var bytes=await File.ReadAllBytesAsync(Path.Combine(root,"snapshot.json"));
  var vm=new MainWindowViewModel(coordinator,cache);vm.SetSnapshot(old);var held=new HeldContext();var original=SynchronizationContext.Current;Task run;
  try{SynchronizationContext.SetSynchronizationContext(held);run=vm.RefreshAsync();}finally{SynchronizationContext.SetSynchronizationContext(original);}
  var timeout=DateTime.UtcNow.AddSeconds(5);while(held.Pending.Count<4&&DateTime.UtcNow<timeout)await Task.Delay(5);
  Assert.True(held.Pending.Count>=4,"Three phase posts and the completed coordinator continuation must be held.");Assert.True(vm.CanCancelRefresh);vm.CancelRefresh();
  while(!run.IsCompleted&&DateTime.UtcNow<timeout){held.Drain();await Task.Delay(5);}await run.WaitAsync(TimeSpan.FromSeconds(5));
  Assert.Equal("Refresh cancelled",vm.RefreshMessage);Assert.Same(old,coordinator.CommittedSnapshot);Assert.Equal(now,vm.LastCheckedAt);Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(root,"snapshot.json")));Assert.True(vm.CanApplyUpdate(row));vm.StopDependencyChecks();
 }}
