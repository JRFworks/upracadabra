using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeCancellationTests:IDisposable
{
 readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-native-cancellation-"+Guid.NewGuid().ToString("N"));
 sealed class Progress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress p){}}
 static readonly IProgress<AppUpdateProgress> Ignore=new Progress();
 static (UpdatePlanningRequest Request,UpdatePlanCandidate Target) Record(string key="copy")
 {var now=DateTimeOffset.UtcNow;var app=new InstalledApp("product:"+key+":machine","Fixture","Publisher","1.0",null,"machine","",["fixture"]){ProductCode=key,InstallerType="exe",IdentityEvidence=[new("registry",key,"Fixture","Publisher","1.0","machine","64")]};var request=new UpdatePlanningRequest(app,new("Fixture.Package","2.0","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),now));return(request,new("winget",request.SnapshotFingerprint,request.Goal,ManifestResolver.PublicSourceId,"Fixture.Package","2.0","1.0","machine",null,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,now));}
 static Task<AppUpdateResult> Verify(NativeInstallOutcome outcome)=>Task.FromResult(new AppUpdateResult(outcome.Status=="Ok","Actual controlled target check",outcome.Status));
 [Fact]public async Task NativeAsyncDownloadCancellationCrossesRealJournalAndAllowsSameDifferentAndRestartRetry()
 {
  var record=Record();var journal=new FileUpdateAttemptJournal(root);var primary=new TaskCompletionSource<NativeInstallOutcome>();var observer=new TaskCompletionSource<NativeInstallOutcome>();using var ct=new CancellationTokenSource();var observations=0;var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var resultTask=new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{report(new(AppUpdatePhase.Downloading,10));entered.TrySetResult();return new(primary.Task,()=>{observations++;return observer.Task;},()=>primary.TrySetCanceled());},Verify,Ignore,ct.Token),ct.Token);
  await entered.Task;ct.Cancel();observer.SetResult(new("DownloadError",unchecked((int)0x800704C7)));var result=await resultTask;
  Assert.Equal(1,observations);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal("Cancelled",result.Status);Assert.False(result.ReconciliationRequired);var restarted=new FileUpdateAttemptJournal(root);Assert.Equal(UpdateJournalState.Clear,(await restarted.ReadAsync(default)).State);await new UpdateAttemptCoordinator(restarted).EnsureClearAsync(record.Request.Installed,default);await new UpdateAttemptCoordinator(restarted).EnsureClearAsync(Record("other").Request.Installed,default);
 }
 [Fact]public async Task CancelBeforeNativeInvocationNeverStartsAndIsRetryable()
 {using var ct=new CancellationTokenSource();ct.Cancel();var starts=0;var result=await NativeUpdateOperationRunner.RunAsync(_=>{starts++;throw new InvalidOperationException();},Verify,Ignore,ct.Token);Assert.Equal(0,starts);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);}
 [Fact]public async Task NativeCancellationWithoutAnIndependentReceiptCannotClaimNoStartOrCompletion()
 {var primary=Task.FromCanceled<NativeInstallOutcome>(new(true));var result=await NativeUpdateOperationRunner.RunAsync(_=>new(primary,()=>null,()=>{}),Verify,Ignore,default);Assert.True(result.ReconciliationRequired);Assert.Equal(UpdateCompletionEvidence.Unknown,result.CompletionEvidence);}
 [Theory][InlineData(false)][InlineData(true)]public async Task CancelAfterLaunchOrWithStaleDownloadProgressWaitsForActualInstallerCompletion(bool staleDownload)
 {
  var record=Record();var journal=new FileUpdateAttemptJournal(root);using var ct=new CancellationTokenSource();var primary=new TaskCompletionSource<NativeInstallOutcome>();var observer=new TaskCompletionSource<NativeInstallOutcome>();var cancels=0;var cancellationObserved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var running=new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{report(new(staleDownload?AppUpdatePhase.Downloading:AppUpdatePhase.Installing,30));entered.TrySetResult();return new(primary.Task,()=>observer.Task,()=>{cancels++;primary.TrySetCanceled();cancellationObserved.TrySetResult();});},Verify,Ignore,ct.Token),ct.Token);
  await entered.Task;ct.Cancel();Assert.False(running.IsCompleted);await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(Record("other").Request.Installed,default));
  if(staleDownload){await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(1,cancels);observer.SetResult(new("Ok"));}else{Assert.Equal(0,cancels);primary.SetResult(new("Ok"));}var result=await running;Assert.True(result.VerifiedUpdated);Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root).ReadAsync(default)).State);
 }
 [Fact]public async Task KnownInstallerCancellationFinishesGlobalExclusionButKeepsOnlyItsOwnInstallationHeld()
 {
  var record=Record();var journal=new FileUpdateAttemptJournal(root);
  var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{report(new(AppUpdatePhase.Installing));return new(Task.FromResult(new NativeInstallOutcome("InstallError",unchecked((int)0x80070642),1602)),()=>null,()=>throw new InvalidOperationException());},Verify,Ignore,default),default);
  Assert.False(result.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);var restarted=new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root));await restarted.EnsureClearAsync(Record("other").Request.Installed,default);await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>restarted.EnsureClearAsync(record.Request.Installed,default));
 }
 [Fact]public async Task NoObserverMeansCancellationDoesNotAbandonTheOnlyNativeCompletionChannel()
 {using var ct=new CancellationTokenSource();var terminal=new TaskCompletionSource<NativeInstallOutcome>();var cancelCalls=0;var running=NativeUpdateOperationRunner.RunAsync(report=>{report(new(AppUpdatePhase.Downloading));return new(terminal.Task,()=>null,()=>cancelCalls++);},Verify,Ignore,ct.Token);ct.Cancel();Assert.False(running.IsCompleted);Assert.Equal(0,cancelCalls);terminal.SetResult(new("Ok"));Assert.True((await running).VerifiedUpdated);}
 sealed class DurableBeginBarrier(FileUpdateAttemptJournal inner):ICompletedUpdateAttemptJournal
 {
  public readonly TaskCompletionSource Begun=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public readonly TaskCompletionSource ReturnBegin=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>inner.ReadAsync(ct);
  public async Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,CancellationToken ct)
  {
   var result=await inner.BeginAsync(request,target,ct);
   Assert.True(result.Recorded);Begun.SetResult();await ReturnBegin.Task;return result;
  }
  public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>inner.RecordTerminalObservationAsync(id,ct);
  public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>inner.ArchiveVerifiedAsync(id,ct);
  public Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct)=>inner.RecordCompletionAsync(id,evidence,ct);
  public Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid id,CancellationToken ct)=>inner.PreserveCompletedAsync(id,ct);
 }
 [Theory][InlineData(false)][InlineData(true)]public async Task CancellationAtControlledDurableBeginBoundaryRetainsOwnershipUntilCompletion(bool afterHandoff)
 {
  var journal=new FileUpdateAttemptJournal(root);var barrier=new DurableBeginBarrier(journal);var r=Record();using var ct=new CancellationTokenSource();var calls=0;
  var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var finish=new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
  var running=new UpdateAttemptCoordinator(barrier).ExecuteAsync(r.Request,r.Target,()=>{calls++;entered.SetResult();return finish.Task;},ct.Token);
  await barrier.Begun.Task.WaitAsync(TimeSpan.FromSeconds(3));
  Assert.Equal(UpdateJournalState.NeedsReconciliation,(await new FileUpdateAttemptJournal(root).ReadAsync(default)).State);
  if(afterHandoff)
  {
   barrier.ReturnBegin.SetResult();await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));ct.Cancel();
   Assert.False(running.IsCompleted);
   await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(Record("other").Request.Installed,default));
   finish.SetResult(new(false,"Executor independently confirmed no start","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation});
  }
  else{ct.Cancel();barrier.ReturnBegin.SetResult();}
  var result=await running.WaitAsync(TimeSpan.FromSeconds(3));
  Assert.Equal(afterHandoff?1:0,calls);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);
  Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root).ReadAsync(default)).State);
 }
 sealed class CancelBoundaryBackend(bool duringApply):IAppUpdateBackend
 {
  int preparations;public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){if(++preparations>1&&!duringApply)throw new OperationCanceledException();return Task.FromResult(new AppUpdateReview(row,"Publisher",[],[],false,DateTimeOffset.UtcNow));}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>throw new OperationCanceledException();
 }
 sealed class QueueProgress:IProgress<BatchUpdateProgress>{public void Report(BatchUpdateProgress progress){}}
 [Theory][InlineData(false)][InlineData(true)]public async Task BatchCancellationCarriesNoStartOnlyBeforeApplyWasInvoked(bool duringApply)
 {
  var r=Record();var row=new AppRow(r.Request.Installed,new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Fixture.Package","2.0","","unknown","unknown",null){Scope="machine"},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false);row=NativeScanFixture.Available(row);var coordinator=new BatchUpdateCoordinator(new CancelBoundaryBackend(duringApply));var ready=await coordinator.PrepareAsync([row],default);var result=await coordinator.ConfirmAsync(ready,ready.CreateConfirmation(),new QueueProgress(),default);var item=Assert.Single(result.Items);Assert.NotNull(item.NativeResult);Assert.Equal(duringApply?UpdateCompletionEvidence.Unknown:UpdateCompletionEvidence.NoMutation,item.NativeResult.CompletionEvidence);Assert.Equal(duringApply?BatchItemDisposition.Uncertain:BatchItemDisposition.Cancelled,item.Disposition);
 }
 [Fact]public async Task InstallerCancellationStillReconcilesAnActuallyVerifiedSameCopyTarget()
 {
  var r=Record();var calls=0;var journal=new FileUpdateAttemptJournal(root);var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(r.Request,r.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{report(new(AppUpdatePhase.Installing));return new(Task.FromResult(new NativeInstallOutcome("InstallError",unchecked((int)0x80070642),1602)),()=>null,()=>{});},outcome=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Exact controlled same-copy target verified after installer cancellation","InstallError"));},Ignore,default),default);Assert.Equal(1,calls);Assert.True(result.VerifiedUpdated);Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root).ReadAsync(default)).State);
 }
 [Fact]public async Task NativeCompletionFollowedByVerificationFailureNeverPoisonsUnrelatedApps()
 {
  var r=Record();var journal=new FileUpdateAttemptJournal(root);var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(r.Request,r.Target,()=>NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new NativeInstallOutcome("Ok")),()=>null,()=>{}),_=>throw new IOException("Controlled read-only verification failure"),Ignore,default),default);
  Assert.False(result.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);await new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(Record("other").Request.Installed,default);await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(r.Request.Installed,default));
 }
 [Fact]public async Task CancellationBeforeJournalGateReturnsNoMutationWithoutHandoffOrRecord()
 {
  var r=Record();var journal=new FileUpdateAttemptJournal(root);var calls=0;
  var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(r.Request,r.Target,()=>{calls++;throw new InvalidOperationException();},new CancellationToken(true));
  Assert.Equal(0,calls);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
 }
 sealed class CancelAtBeginJournal:IVerifiedUpdateAttemptJournal
 {
  public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>Task.FromResult(new UpdateJournalReadResult(UpdateJournalState.Clear,[],"Controlled empty journal"));
  public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct)=>throw new OperationCanceledException();
  public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>throw new InvalidOperationException();
  public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>throw new InvalidOperationException();
 }
 [Fact]public async Task CancellationAtBeginBeforeRecordCreationReturnsNoMutation()
 {
  var r=Record();var calls=0;var result=await new UpdateAttemptCoordinator(new CancelAtBeginJournal()).ExecuteAsync(r.Request,r.Target,()=>{calls++;throw new InvalidOperationException();},default);
  Assert.Equal(0,calls);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);
 }
 sealed class GateCancellationBackend(FileUpdateAttemptJournal journal,UpdatePlanningRequest request,UpdatePlanCandidate target):IAppUpdateBackend
 {
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(row,"Publisher",[],[],false,DateTimeOffset.UtcNow));
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>new UpdateAttemptCoordinator(journal).ExecuteAsync(request,target,()=>throw new InvalidOperationException("No handoff is allowed"),new CancellationToken(true));
 }
 [Theory][InlineData(false)][InlineData(true)]public async Task SingleAndBatchKeepPreHandoffCancellationAsNoMutation(bool batch)
 {
  var r=Record();var journal=new FileUpdateAttemptJournal(root);var backend=new GateCancellationBackend(journal,r.Request,r.Target);
  var row=new AppRow(r.Request.Installed,new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Fixture.Package","2.0","","unknown","unknown",null){Scope="machine"},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false);row=NativeScanFixture.Available(row);AppUpdateResult result;
  if(batch){var coordinator=new BatchUpdateCoordinator(backend);var ready=await coordinator.PrepareAsync([row],default);var outcome=await coordinator.ConfirmAsync(ready,ready.CreateConfirmation(),new QueueProgress(),default);var item=Assert.Single(outcome.Items);Assert.Equal(BatchItemDisposition.Cancelled,item.Disposition);result=Assert.IsType<AppUpdateResult>(item.NativeResult);}
  else{var coordinator=new AppUpdateCoordinator(backend);var ready=await coordinator.PrepareAsync(row,null,default);result=await coordinator.ConfirmAsync(ready,ready.Fingerprint,Ignore,default);}
  Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
 }
 public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
