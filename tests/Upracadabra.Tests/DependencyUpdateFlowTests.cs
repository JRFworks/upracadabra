using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class DependencyUpdateFlowTests
{
 internal static AppUpdateReview Review()
 {
  var app=UpdaterDependencyPolicyTests.App();var now=DateTimeOffset.UtcNow;
  var release=new ReleaseMetadata(ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380","","x64","msix",null){Scope="user",SourceUpdatedAt=now};
  var row=new AppRow(app,new(MatchConfidence.High,CheckOutcome.Success,release,VersionRelation.Greater,now,"fixture")
   {NativeTargetProof=new(release,release,app.Identity,app.InstalledVersion!,"1.29.379","user",true,VersionRelation.Greater,now,now)},AppStatus.UpdateAvailable,false);
  return new(row,"Microsoft",[],[],false,now){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1};
 }
 [Fact] public async Task Unsupported_dependency_mapping_cannot_fall_through_to_native_or_begin()
 {
  var review=Review();review=review with{Row=review.Row with{Catalog=review.Row.Catalog with{Latest=review.Row.Catalog.Latest! with{Version="1.30.1"}}}};
  var journal=new NeverJournal();var identity=new NeverIdentity();
  var backend=new Upracadabra.Platform.Windows.AppUpdates.WinGetAppUpdateBackend(identityGuard:identity,attempts:new UpdateAttemptCoordinator(journal));
  var result=await backend.ApplyAsync(review,new Progress<AppUpdateProgress>(),default);
  Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.VerifiedUpdated);Assert.Equal(0,identity.Calls);Assert.Equal(0,journal.Calls);
 }
 [Fact]public async Task Unsupported_dependency_mapping_cannot_enter_parent_preparation()
 {var row=Review().Row;row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version="1.30.1"}}};var journal=new NeverJournal();var identity=new NeverIdentity();var backend=new Upracadabra.Platform.Windows.AppUpdates.WinGetAppUpdateBackend(identityGuard:identity,attempts:new UpdateAttemptCoordinator(journal));var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>backend.PrepareAsync(row,null,default));Assert.Contains("mapping",error.Message);Assert.Equal(0,identity.Calls);Assert.Equal(0,journal.Calls);}
 private sealed class NeverIdentity:Upracadabra.Platform.Windows.AppUpdates.INativeProductIdentityGuard
 {public int Calls;public Task ValidateAsync(Upracadabra.Core.Inventory.InstalledApp app,string package,CancellationToken ct){Calls++;throw new InvalidOperationException("No ordinary native preparation allowed.");}}
 private sealed class NeverJournal:IVerifiedUpdateAttemptJournal
 {public int Calls;public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct){Calls++;throw new InvalidOperationException();}public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct){Calls++;throw new InvalidOperationException();}public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>throw new InvalidOperationException();public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>throw new InvalidOperationException();}
 [Fact] public async Task Old_registration_after_zero_native_completion_is_pending_after_exit()
 {
  var order=new List<string>();var gate=new NativeReadLifetime();gate.RegisterRoots(()=>order.Add("roots"));
  var flow=new DependencyUpdateFlow(gate,()=>{order.Add("old-worker-exit");return Task.CompletedTask;},(r,p,c)=>{order.Add("worker-exit");return Task.FromResult(new DependencyWorkerResult(new(false,"native ended","Ok",0,0){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted},true));},(t,c)=>{order.Add("os");return Task.FromResult<IReadOnlyList<DependencyRegistration>>([UpdaterDependencyPolicyTests.Registration() with{Version="1.29.379.0"}]);},"S-1-5-21-fixture",1);
  var result=await flow.ApplyAsync(Review(),new Progress<AppUpdateProgress>(),default);
  Assert.Equal("PendingRegistration",result.Status);Assert.False(result.VerifiedUpdated);Assert.Equal(0,result.HResult);Assert.True(gate.Paused);Assert.Equal(new[]{"old-worker-exit","roots","worker-exit","os"},order);
 }
 [Fact] public async Task Delayed_exact_activation_verifies_after_worker_exit()
 {
  var calls=0;var gate=new NativeReadLifetime();
  var flow=new DependencyUpdateFlow(gate,()=>Task.CompletedTask,(r,p,c)=>Task.FromResult(new DependencyWorkerResult(new(false,"native ended","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted},true)),(t,c)=>Task.FromResult<IReadOnlyList<DependencyRegistration>>([++calls==1?UpdaterDependencyPolicyTests.Registration() with{Staged=true}:UpdaterDependencyPolicyTests.Registration()]),"S-1-5-21-fixture",2,TimeSpan.Zero);
  var result=await flow.ApplyAsync(Review(),new Progress<AppUpdateProgress>(),default);Assert.True(result.VerifiedUpdated);Assert.Equal(2,calls);Assert.False(gate.Paused);
 }
 [Theory][InlineData(false,UpdateCompletionEvidence.NativeOperationCompleted)][InlineData(true,UpdateCompletionEvidence.Unknown)]
 public async Task Unknown_exit_or_completion_never_checks_os(bool exit,UpdateCompletionEvidence evidence)
 {
  var checks=0;var flow=new DependencyUpdateFlow(new(),()=>Task.CompletedTask,(r,p,c)=>Task.FromResult(new DependencyWorkerResult(new(false,"unknown","Uncertain"){CompletionEvidence=evidence},exit)),(t,c)=>{checks++;return Task.FromResult<IReadOnlyList<DependencyRegistration>>([UpdaterDependencyPolicyTests.Registration()]);},"S-1-5-21-fixture",1);
  var result=await flow.ApplyAsync(Review(),new Progress<AppUpdateProgress>(),default);Assert.False(result.VerifiedUpdated);Assert.True(result.ReconciliationRequired);Assert.Equal(0,checks);
 }
 [Theory]
 [InlineData("DownloadError",unchecked((int)0x800704C7),0u,"Cancelled",UpdateCompletionEvidence.NoMutation)]
 [InlineData("DownloadError",unchecked((int)0x80004004),0u,"Cancelled",UpdateCompletionEvidence.NoMutation)]
 [InlineData("DownloadError",0,1602u,"Cancelled",UpdateCompletionEvidence.NoMutation)]
 [InlineData("InstallError",unchecked((int)0x80073D28),0u,"InstallError",UpdateCompletionEvidence.NativeOperationCompleted)]
 [InlineData("InstallError",unchecked((int)0x80004005),1603u,"InstallError",UpdateCompletionEvidence.NativeOperationCompleted)]
 [InlineData("InstallError",unchecked((int)0x80070642),1602u,"Cancelled",UpdateCompletionEvidence.NativeOperationCompleted)]
 public async Task Native_terminal_failure_or_cancellation_keeps_truthful_classification_without_activation_wait(string status,int code,uint installer,string expected,UpdateCompletionEvidence evidence)
 {
  var gate=new NativeReadLifetime();var checks=0;var flow=new DependencyUpdateFlow(gate,()=>Task.CompletedTask,async(r,p,c)=>new(await Upracadabra.Platform.Windows.AppUpdates.NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new Upracadabra.Platform.Windows.AppUpdates.NativeInstallOutcome(status,code,installer)),()=>null,()=>{}),_=>throw new InvalidOperationException("No native postverification."),p,c,deferVerification:true),true),(t,c)=>{checks++;return Task.FromResult<IReadOnlyList<DependencyRegistration>>([UpdaterDependencyPolicyTests.Registration() with{Version="1.29.379.0"}]);},"S-1-5-21-fixture",1);
  var result=await flow.ApplyAsync(Review(),new Progress<AppUpdateProgress>(),default);
  Assert.Equal(expected,result.Status);Assert.Equal(status,result.NativeStatus);Assert.Equal(code,result.HResult);Assert.Equal(installer,result.InstallerCode);Assert.Equal(evidence,result.CompletionEvidence);Assert.Equal(expected=="Cancelled"?BatchItemDisposition.Cancelled:BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));Assert.False(gate.Paused);Assert.Equal(0,checks);Assert.DoesNotContain("waiting for Windows",result.Message);
 }

}
