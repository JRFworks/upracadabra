using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class DependencyActivationRefreshTests
{
    private sealed class Inventory:IInventoryReader
    {
        public int Calls;public TaskCompletionSource<InventorySnapshot> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Interlocked.Increment(ref Calls);return Result.Task;}
    }
    private sealed class Resolver(CatalogResult catalog):ICatalogResolver
    {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog with{Relation=VersionRelation.Equal,CheckedAt=DateTimeOffset.UtcNow});}
    private sealed class Recovery(DependencyActivation activation):IDependencyReconciliation
    {public TaskCompletionSource<DependencyReconciliationState>? Held;public bool Pending;public int Calls;public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct){Calls++;return Held?.Task??Task.FromResult(new DependencyReconciliationState(Pending,Pending?"Waiting for activation":"Activated",Pending?[]:[activation]));}}
    private static (MainWindowViewModel Vm,Inventory Inventory,Recovery Recovery,AppRow Row,InstalledApp Active) Setup()
    {
        var row=DependencyUpdateFlowTests.Review().Row;var inventory=new Inventory();
        var recovery=new Recovery(new(Guid.NewGuid(),UpdatePlanningRequest.Fingerprint(row.Installed),"1.29.380","1.29.380.0"));
        var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver(row.Catalog)),dependency:recovery){UpdatesOnly=false};
        vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
        return(vm,inventory,recovery,row,row.Installed with{InstalledVersion="1.29.380.0"});
    }
    private static async Task<bool> Wait(Func<bool> test){for(var i=0;i<100&&!test();i++)await Task.Delay(5);return test();}
    private static InventorySnapshot Snapshot(InstalledApp app)=>new([app],[],DateTimeOffset.UtcNow);
    [Fact]
    public async Task LateWindowsActivationOnSavedListDoesNotStartUnrequestedNetworkScan()
    {
        var fixture = Setup();
        var data = Directory.CreateTempSubdirectory("upr-local-");
        try
        {
            var cache = new SnapshotCache(data.FullName);
            var now = DateTimeOffset.UtcNow;
            await cache.SaveAsync(new([fixture.Row], [], now, now, true), default);
            var preferences = new ScanPreferences();
            preferences.Save(new(AtStartup: false));
            var vm = new MainWindowViewModel(new RefreshCoordinator(fixture.Inventory,
                new Resolver(fixture.Row.Catalog), preferences: preferences), cache, dependency: fixture.Recovery);
            await vm.InitializeAsync();
            fixture.Inventory.Result.SetResult(Snapshot(fixture.Active));
            await vm.CheckDependencyAsync();
            await vm.ActivationRefreshTask;
            Assert.Equal(0, fixture.Inventory.Calls);
            Assert.False(vm.RefreshOperationActive);
            Assert.Empty(vm.AutomaticUpdateQueue);
            await vm.RefreshAsync();
            Assert.Equal(1, fixture.Inventory.Calls);
            Assert.Equal("1.29.380.0", Assert.Single(vm.VisibleApps).Installed.InstalledVersion);
        }
        finally { data.Delete(true); }
    }
    [Fact]public async Task Exact_activation_suppresses_old_action_before_event_then_refreshes_real_inventory_once()
    {
        var f=Setup();var safeAtEvent=false;f.Vm.DependencyActivated+=_=>safeAtEvent=!f.Vm.CanApplyUpdate(f.Row)&&f.Vm.UpdateCount==0;
        await f.Vm.CheckDependencyAsync();Assert.True(safeAtEvent);Assert.True(await Wait(()=>f.Inventory.Calls==1));
        Assert.True(f.Vm.VisibleApps.Single().IsStale);Assert.Equal("1.29.379.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);
        var concurrent=f.Vm.RefreshAsync();await f.Vm.CheckDependencyAsync();Assert.Equal(1,f.Inventory.Calls);
        f.Inventory.Result.SetResult(Snapshot(f.Active));await concurrent;Assert.True(await Wait(()=>!f.Vm.IsRefreshing));
        Assert.Equal("1.29.380.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);Assert.Equal(0,f.Vm.UpdateCount);Assert.False(f.Vm.CanApplyUpdate(f.Row));Assert.Equal(1,f.Inventory.Calls);f.Vm.StopDependencyChecks();
    }
    [Fact]public async Task Failed_automatic_refresh_preserves_information_and_blocks_old_target_until_retry()
    {
        var f=Setup();f.Inventory.Result.SetException(new IOException("synthetic unavailable"));await f.Vm.CheckDependencyAsync();
        Assert.True(await Wait(()=>f.Inventory.Calls==1&&!f.Vm.IsRefreshing));Assert.Equal(1,f.Vm.TotalCount);Assert.True(f.Vm.VisibleApps.Single().IsStale);Assert.Equal(0,f.Vm.UpdateCount);Assert.False(f.Vm.CanApplyUpdate(f.Row));Assert.Contains(f.Vm.CoverageWarnings,x=>x.Contains("registration",StringComparison.OrdinalIgnoreCase));
        f.Inventory.Result=new(TaskCreationOptions.RunContinuationsAsynchronously);f.Inventory.Result.SetResult(Snapshot(f.Active));await f.Vm.RefreshAsync();Assert.Equal("1.29.380.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);f.Vm.StopDependencyChecks();
    }
    [Theory][InlineData("native")][InlineData("own")]
    public async Task Activation_finishing_during_busy_operation_defers_refresh_until_idle(string busy)
    {
        var f=Setup();f.Recovery.Held=new(TaskCreationOptions.RunContinuationsAsynchronously);var check=f.Vm.CheckDependencyAsync();
        // Work can already own a lease when an outstanding OS check completes.
        if(busy=="native")f.Vm.SetAppUpdateBusy(true);else if(busy=="own")f.Vm.SetOwnUpdateBusy(true);
        f.Recovery.Held.SetResult(new(false,"Activated",[new(Guid.NewGuid(),UpdatePlanningRequest.Fingerprint(f.Row.Installed),"1.29.380","1.29.380.0")]));await check;
        Assert.Equal(0,f.Inventory.Calls);Assert.Equal(0,f.Vm.UpdateCount);
        f.Inventory.Result.SetResult(Snapshot(f.Active));if(busy=="own")f.Vm.SetOwnUpdateBusy(false);else f.Vm.SetAppUpdateBusy(false);
        Assert.True(await Wait(()=>f.Inventory.Calls==1&&!f.Vm.IsRefreshing));f.Vm.StopDependencyChecks();
    }
    [Fact]
    public async Task Command_lease_defers_automatic_refresh_and_releases_it_on_disposal()
    {
        var f = Setup();
        try
        {
            using (var lease = f.Vm.TryBeginUpdateCommand())
            {
                Assert.NotNull(lease);
                await f.Vm.CheckDependencyAsync();
                Assert.True(Assert.Single(f.Vm.VisibleApps).IsStale);
                Assert.Equal(0, f.Inventory.Calls);
                f.Inventory.Result.SetResult(Snapshot(f.Active));
            }

            // Disposal must start this refresh on its own. Polling again here can
            // race its continuation on the test runner, outside the UI dispatcher.
            await f.Vm.ActivationRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, f.Inventory.Calls);
            Assert.False(f.Vm.IsRefreshing);
            Assert.Equal(f.Active.InstalledVersion, Assert.Single(f.Vm.VisibleApps).Installed.InstalledVersion);

            await f.Vm.CheckDependencyAsync();
            await f.Vm.ActivationRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, f.Inventory.Calls);
        }
        finally { f.Vm.StopDependencyChecks(); }
    }
    [Fact]public async Task Already_running_manual_refresh_coalesces_activation_without_restarting_inventory()
    {
        var f=Setup();var refresh=f.Vm.RefreshAsync();Assert.True(await Wait(()=>f.Inventory.Calls==1));await f.Vm.CheckDependencyAsync();f.Inventory.Result.SetResult(Snapshot(f.Active));await refresh;
        Assert.Equal(1,f.Inventory.Calls);Assert.Equal("1.29.380.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);f.Vm.StopDependencyChecks();
    }
    [Fact]public async Task Stale_activation_does_not_invalidate_newer_snapshot_or_start_refresh()
    {
        var f=Setup();var newer=f.Row with{Installed=f.Active,Catalog=f.Row.Catalog with{Relation=VersionRelation.Equal},Status=AppStatus.NoNewerCatalogVersion};f.Vm.SetSnapshot(new([newer],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await f.Vm.CheckDependencyAsync();Assert.Equal(0,f.Inventory.Calls);Assert.False(f.Vm.VisibleApps.Single().IsStale);f.Vm.StopDependencyChecks();
    }
    [Fact]public async Task Close_during_automatic_inventory_rejects_late_snapshot()
    {
        var f=Setup();await f.Vm.CheckDependencyAsync();Assert.True(await Wait(()=>f.Inventory.Calls==1));f.Vm.StopDependencyChecks();f.Inventory.Result.SetResult(Snapshot(f.Active));Assert.True(await Wait(()=>!f.Vm.IsRefreshing));Assert.Equal("1.29.379.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);Assert.True(f.Vm.VisibleApps.Single().IsStale);
    }
    [Fact]public async Task Cancelled_automatic_refresh_keeps_old_target_suppressed_and_ignores_late_inventory()
    {
        var f=Setup();await f.Vm.CheckDependencyAsync();Assert.True(await Wait(()=>f.Inventory.Calls==1));f.Vm.CancelRefresh();await f.Vm.ActivationRefreshTask;
        Assert.True(f.Vm.VisibleApps.Single().IsStale);Assert.Equal(0,f.Vm.UpdateCount);Assert.False(f.Vm.CanApplyUpdate(f.Row));
        f.Inventory.Result.TrySetResult(Snapshot(f.Active));await Task.Delay(20);Assert.Equal("1.29.379.0",f.Vm.VisibleApps.Single().Installed.InstalledVersion);f.Vm.StopDependencyChecks();
    }
    [Fact]public void Late_activation_cannot_rewrite_a_newer_result()
    {
        var f=Setup();var id=Guid.NewGuid();var result=new AppUpdateResult(false,"Newer attempt failed","InstallError"){AttemptId=id,AttemptSnapshotFingerprint=UpdatePlanningRequest.Fingerprint(f.Row.Installed),CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
        var current=new BatchUpdateResult([new(f.Row,BatchItemDisposition.Failed,result.Message,result)],1,false);
        Assert.Same(current,DependencyResultReconciliation.Apply(current,new(id,result.AttemptSnapshotFingerprint,"1.29.380","1.29.380.0")));f.Vm.StopDependencyChecks();
    }
    [Fact]public async Task Reentrant_activation_callback_joins_already_published_refresh_task()
    {
        var f=Setup();Task? nested=null;var reentered=false;f.Vm.DependencyActivated+=_=>{if(!reentered){reentered=true;nested=f.Vm.RefreshAsync();}};
        var running=f.Vm.RefreshAsync();
        try{Assert.Same(running,nested);Assert.True(await Wait(()=>f.Inventory.Calls==1));}
        finally{f.Inventory.Result.TrySetResult(Snapshot(f.Active));try{await running;if(nested is not null)await nested;}catch(NullReferenceException){}f.Vm.StopDependencyChecks();}
    }
    [Fact]public async Task Pending_registration_never_reacquires_inventory()
    {var f=Setup();f.Recovery.Pending=true;await f.Vm.CheckDependencyAsync();await f.Vm.RefreshAsync();Assert.Equal(0,f.Inventory.Calls);Assert.True(f.Vm.NativeReadsPaused);f.Vm.StopDependencyChecks();}
}
