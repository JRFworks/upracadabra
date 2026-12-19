using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ProductionUpdateJournalTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-production-journal-"+Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now=new(2026,10,14,22,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now;}
    private FileUpdateAttemptJournal Journal=>new(root,new Clock());
    private UpdateAttemptCoordinator Coordinator=>new(Journal);
    private string Active=>Path.Combine(root,FileUpdateAttemptJournal.FileName);
    private static UpdatePlanningRequest Request(string? channel="")
    {
        var app=new InstalledApp("copy","Fixture product","Fixture publisher","1.0","x64","machine",channel,["synthetic"])
        {ProductCode="copy-code",InstallerType="inno",IdentityEvidence=[new("registry","copy-code","Fixture product","Fixture publisher","1.0","machine","64")]};
        return new(app,new("Fixture.Package","2.0",channel!,ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(app),Now));
    }
    private static UpdatePlanCandidate Target(UpdatePlanningRequest r)=>new("winget",r.SnapshotFingerprint,r.Goal,"fixture-source","Fixture.Package","2.0","1.0",r.Installed.Scope,r.Installed.Architecture,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,Now);
    [Fact]public async Task DefaultNativeChannelPersistsAndReconcilesWithoutBecomingUnknown()
    {var r=Request();Assert.True((await Journal.BeginAsync(r,Target(r),default)).Recorded);var attempt=Assert.Single((await Journal.ReadAsync(default)).Attempts);Assert.Equal("",attempt.Original.Channel);Assert.Equal(UpdateReconciliationState.RegistrationUnchanged,UpdateReconciliationPolicy.Assess(new(attempt.Original,Now,Now),new([attempt.Original],[],Now),Now).State);}
    [Fact]public async Task NullChannelCannotGainJournalExecutionBinding()
    {var r=Request(null);Assert.False((await Journal.BeginAsync(r,Target(r),default)).Recorded);Assert.False(File.Exists(Active));}
    [Fact]public async Task ClearPreparationHasNoJournalWrites()
    {Assert.Equal(7,await Coordinator.PrepareAsync(()=>Task.FromResult(7),default));Assert.False(Directory.Exists(root));}
    [Fact]public async Task PendingPreparationNeverInvokesTheInnerCheck()
    {var r=Request("stable");await Journal.BeginAsync(r,Target(r),default);var calls=0;var e=await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>Coordinator.PrepareAsync(()=>{calls++;return Task.FromResult(7);},default));Assert.Equal(AppUpdatePreparationStage.Reconciliation,e.Failure.Stage);Assert.Equal(0,calls);}
    [Fact]public async Task JournalChangingDuringPreparationDiscardsItsResult()
    {var r=Request("stable");var e=await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>Coordinator.PrepareAsync(async()=>{await Journal.BeginAsync(r,Target(r),default);return 7;},default));Assert.Equal(AppUpdatePreparationStage.Reconciliation,e.Failure.Stage);}
    [Fact]public async Task DurableBeginIsPresentBeforeTheHandoffDelegate()
    {var r=Request("stable");await Coordinator.ExecuteAsync(r,Target(r),async()=>{Assert.Equal(UpdateJournalState.NeedsReconciliation,(await Journal.ReadAsync(default)).State);Assert.NotEmpty(File.ReadAllBytes(Active));return new(false,"Not verified","Failed");},default);Assert.NotNull(Assert.Single((await Journal.ReadAsync(default)).Attempts).TerminalAt);}
    [Fact]public async Task VerifiedCompletionArchivesOnlyItsAttemptAndAllowsNextConfirmedAttempt()
    {
        var r=Request("stable");var calls=0;
        for(var i=0;i<2;i++){var result=await Coordinator.ExecuteAsync(r,Target(r),()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Verified fixture","Ok"));},default);Assert.True(result.VerifiedUpdated);Assert.Equal(UpdateJournalState.Clear,(await Journal.ReadAsync(default)).State);}
        Assert.Equal(2,calls);Assert.Equal(2,Directory.GetFiles(root,"completed-*.jsonl").Length);Assert.False(File.Exists(Active));
        Assert.All(Directory.GetFiles(root,"completed-*.jsonl"),p=>Assert.Equal(2,File.ReadAllLines(p).Length));
    }
    [Theory][InlineData("Failed")][InlineData("Cancelled")][InlineData("Ok")]
    public async Task EveryUnverifiedTerminalResultRemainsPending(string status)
    {var r=Request("stable");var result=await Coordinator.ExecuteAsync(r,Target(r),()=>Task.FromResult(new AppUpdateResult(false,"Unverified fixture",status)),default);Assert.False(result.VerifiedUpdated);Assert.Equal(status,result.Status);Assert.True(result.ReconciliationRequired);Assert.Equal(UpdateJournalState.NeedsReconciliation,(await Journal.ReadAsync(default)).State);Assert.Empty(Directory.GetFiles(root,"completed-*.jsonl"));}
    [Fact]public async Task ExceptionAfterHandoffLeavesAnUnresolvedBeginAndBlocksAnotherDelegate()
    {var r=Request("stable");var uncertain=await Coordinator.ExecuteAsync(r,Target(r),()=>throw new IOException("Synthetic unknown native outcome"),default);Assert.Equal("Uncertain",uncertain.Status);Assert.True(uncertain.ReconciliationRequired);Assert.Null(Assert.Single((await Journal.ReadAsync(default)).Attempts).TerminalAt);var calls=0;await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>Coordinator.ExecuteAsync(r,Target(r),()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"fixture","Ok"));},default));Assert.Equal(0,calls);}
    [Fact]public async Task CancellationBeforeBeginNeverInvokesHandoff()
    {using var c=new CancellationTokenSource();c.Cancel();var r=Request("stable");var calls=0;var result=await Coordinator.ExecuteAsync(r,Target(r),()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"fixture","Ok"));},c.Token);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);Assert.Equal(0,calls);Assert.False(Directory.Exists(root));}
    [Theory][InlineData("begin")][InlineData("terminal")][InlineData("archive")]
    public async Task StorageFailureCannotPermitAnotherUpdateOrHideVerifiedNativeFacts(string fail)
    {var journal=new FaultJournal(fail);var calls=0;var coordinator=new UpdateAttemptCoordinator(journal);var r=Request("stable");async Task<AppUpdateResult> Run()=>await coordinator.ExecuteAsync(r,Target(r),()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Native verified fixture","Ok"));},default);
        if(fail=="begin"){await Assert.ThrowsAsync<AppUpdatePreparationException>(Run);Assert.Equal(0,calls);}else{var result=await Run();Assert.True(result.VerifiedUpdated);Assert.Equal("Ok",result.Status);Assert.True(result.ReconciliationRequired);Assert.Equal(1,calls);Assert.Equal(fail=="terminal"?0:1,journal.Archives);await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>coordinator.EnsureClearAsync(default));}}
    private sealed class FaultJournal(string fail):IVerifiedUpdateAttemptJournal
    {private readonly Guid id=Guid.NewGuid();private bool pending;public int Archives;public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>Task.FromResult(new UpdateJournalReadResult(pending?UpdateJournalState.NeedsReconciliation:UpdateJournalState.Clear,[],"fixture"));public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct){pending=fail!="begin";return Task.FromResult(new UpdateJournalWriteResult(pending,id,"fixture"));}public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>Task.FromResult(new UpdateJournalWriteResult(fail!="terminal",id,"fixture"));public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct){Archives++;return Task.FromResult(new UpdateJournalWriteResult(false,id,"fixture"));}}
    [Theory][InlineData("wrong-id")][InlineData("no-terminal")][InlineData("collision")]
    public async Task ArchiveCannotClearMismatchedUnfinishedOrCollidingEvidence(string fault)
    {var r=Request("stable");var id=(await Journal.BeginAsync(r,Target(r),default)).AttemptId!.Value;if(fault!="no-terminal")await Journal.RecordTerminalObservationAsync(id,default);var archive=Path.Combine(root,$"completed-{id:N}.jsonl");if(fault=="collision")File.WriteAllText(archive,"Preserve existing");var bytes=File.ReadAllBytes(Active);Assert.False((await Journal.ArchiveVerifiedAsync(fault=="wrong-id"?Guid.NewGuid():id,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(Active));if(fault=="collision")Assert.Equal("Preserve existing",File.ReadAllText(archive));}
    [Fact]public async Task TrustedArchiveAfterTerminalPreservesExactBytes()
    {var r=Request("stable");var id=(await Journal.BeginAsync(r,Target(r),default)).AttemptId!.Value;await Journal.RecordTerminalObservationAsync(id,default);var bytes=File.ReadAllBytes(Active);var archived=await Journal.ArchiveVerifiedAsync(id,default);Assert.True(archived.Recorded,archived.Reason);Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(root,$"completed-{id:N}.jsonl")));Assert.False(File.Exists(Active));}
    [Fact]public async Task ArchivedOldIdCannotClearTheNextTerminalAttempt()
    {var r=Request("stable");var old=(await Journal.BeginAsync(r,Target(r),default)).AttemptId!.Value;await Journal.RecordTerminalObservationAsync(old,default);Assert.True((await Journal.ArchiveVerifiedAsync(old,default)).Recorded);var next=(await Journal.BeginAsync(r,Target(r),default)).AttemptId!.Value;await Journal.RecordTerminalObservationAsync(next,default);var bytes=File.ReadAllBytes(Active);Assert.False((await Journal.ArchiveVerifiedAsync(old,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(Active));}
    [Fact]public async Task NativeProductionGuardBlocksBeforeEligibilityOrComPreparation()
    {
        Directory.CreateDirectory(root);File.WriteAllText(Active,"");var backend=new WinGetAppUpdateBackend(attempts:Coordinator);
        var invalidRow=new AppRow(Request().Installed,new(MatchConfidence.None,CheckOutcome.NotChecked,null,VersionRelation.Unknown,Now,"fixture"),AppStatus.NotChecked,false);
        Assert.False(AppUpdateEligibility.CanReview(invalidRow,DateTimeOffset.UtcNow));
        var e=await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>backend.PrepareAsync(invalidRow,null,default));Assert.Equal(AppUpdatePreparationStage.Reconciliation,e.Failure.Stage);
        var review=new AppUpdateReview(invalidRow,"fixture",[],[],false,Now);var apply=await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>backend.ApplyAsync(review,new InlineProgress(),default));Assert.Equal(AppUpdatePreparationStage.Reconciliation,apply.Failure.Stage);
    }
    private sealed class InlineProgress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress p){}}
    public void Dispose(){var full=Path.GetFullPath(root);if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("Upracadabra-production-journal-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe fixture cleanup");if(Directory.Exists(full))Directory.Delete(full,true);}
}
