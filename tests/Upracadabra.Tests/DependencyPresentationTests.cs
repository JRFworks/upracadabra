using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
public sealed class DependencyPresentationTests
{
 private sealed class Inventory:IInventoryReader{public int Calls;public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;return Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow));}}
 private sealed class Resolver:ICatalogResolver{public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException("No native resolution allowed.");}
 private sealed class Recovery:IDependencyReconciliation{public TaskCompletionSource<DependencyReconciliationState>? Held;public int Calls;public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct){Calls++;return Held?.Task??Task.FromResult(new DependencyReconciliationState(true,"Waiting for Windows activation; automatic checks continue.",[]));}}
 [Fact]public async Task Startup_and_manual_refresh_check_os_and_preserve_existing_information_while_pending()
 {var inventory=new Inventory();var recovery=new Recovery();var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:recovery);vm.SetSnapshot(new([DependencyUpdateFlowTests.Review().Row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await vm.InitializeAsync();await vm.RefreshAsync();Assert.Equal(0,inventory.Calls);Assert.True(recovery.Calls>=2);Assert.Equal(1,vm.TotalCount);Assert.Contains("activation",vm.RefreshMessage);}
 [Fact]public async Task Concurrent_refresh_cannot_skip_an_inflight_activation_check()
 {var inventory=new Inventory();var recovery=new Recovery{Held=new(TaskCreationOptions.RunContinuationsAsynchronously)};var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:recovery);var checking=vm.CheckDependencyAsync();var refresh=vm.RefreshAsync();Assert.Equal(0,inventory.Calls);recovery.Held.SetResult(new(true,"Waiting for activation",[]));await checking;await refresh;Assert.Equal(0,inventory.Calls);}
 [Fact]public async Task Closed_view_rejects_late_activation_and_never_starts_new_checks()
 {var inventory=new Inventory();var recovery=new Recovery{Held=new(TaskCreationOptions.RunContinuationsAsynchronously)};var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,new Resolver()),dependency:recovery);var notifications=0;vm.DependencyActivated+=_=>notifications++;var pending=vm.CheckDependencyAsync();vm.StopDependencyChecks();recovery.Held.SetResult(new(false,"active",[new(Guid.NewGuid(),"snapshot","1.29.380","1.29.380.0")]));await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);await vm.CheckDependencyAsync();await vm.RefreshAsync();Assert.Equal(0,notifications);Assert.Equal(1,recovery.Calls);Assert.Equal(0,inventory.Calls);}
 [Fact]public void Pending_result_is_not_a_failed_or_successful_update()
 {var result=new AppUpdateResult(false,"Waiting for Windows","PendingRegistration"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};Assert.Equal(BatchItemDisposition.PendingRegistration,BatchItemOutcome.Classify(result));}
 [Fact]public void Exact_activation_changes_only_matching_pending_result_and_preserves_native_codes()
 {var id=Guid.NewGuid();var row=DependencyUpdateFlowTests.Review().Row;var native=new AppUpdateResult(false,"pending","PendingRegistration",0,0){AttemptId=id,AttemptSnapshotFingerprint="snapshot",ReconciliationRequired=true,CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};var before=new BatchUpdateResult([new(row,BatchItemDisposition.PendingRegistration,native.Message,native)],1,false);var after=DependencyResultReconciliation.Apply(before,new(id,"snapshot","1.29.380","1.29.380.0"));Assert.Equal(1,after.UpdatedCount);Assert.Equal(0,after.Items[0].NativeResult!.HResult);Assert.False(after.Items[0].NativeResult!.ReconciliationRequired);Assert.Same(before,DependencyResultReconciliation.Apply(before,new(Guid.NewGuid(),"snapshot","1.29.380","1.29.380.0")));Assert.Same(before,DependencyResultReconciliation.Apply(before,new(id,"other","1.29.380","1.29.380.0")));Assert.Same(before,DependencyResultReconciliation.Apply(before,new(id,"snapshot","different","1.29.380.0")));}
}
