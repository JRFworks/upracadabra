using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ScopedUpdateRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-scoped-recovery-"+Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now=new(2026,10,14,22,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now;}
    private FileUpdateAttemptJournal Journal=>new(root,new Clock());
    private string Active=>Path.Combine(root,FileUpdateAttemptJournal.FileName);
    private static UpdatePlanningRequest Request(string id="alpha",string scope="machine",string view="64")
    {
        var app=new InstalledApp("reg:"+scope+":"+view+":"+id,"Fixture "+id,"Fixture publisher","1.0","x64",scope,"stable",["synthetic"])
        {ProductCode=id,InstallerType="inno",IdentityEvidence=[new("registry",id,"Fixture "+id,"Fixture publisher","1.0",scope,view)]};
        return new(app,new("Fixture."+id,"2.0","stable",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(app),Now));
    }
    private static UpdatePlanCandidate Target(UpdatePlanningRequest r)=>new("winget",r.SnapshotFingerprint,r.Goal,"fixture-source",r.Goal.ProductId,"2.0","1.0",r.Installed.Scope,r.Installed.Architecture,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,Now);
    private static AppUpdateResult Failed()=>new(false,"Native installer failed.","InstallError",unchecked((int)0x80070643),1722){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
    private async Task<Guid> Terminal(UpdateCompletionEvidence completion=UpdateCompletionEvidence.NativeOperationCompleted)
    {var r=Request();var j=Journal;var id=(await j.BeginAsync(r,Target(r),default)).AttemptId!.Value;Assert.True((await j.RecordCompletionAsync(id,completion,default)).Recorded);return id;}
    [Fact] public async Task TerminalFailureRetainsAffectedCopyButUnrelatedConfirmedItemCanRun()
    {
        var j=Journal;var c=new UpdateAttemptCoordinator(j);var a=Request();var b=Request("beta");var failed=await c.ExecuteAsync(a,Target(a),()=>Task.FromResult(Failed()),default);
        Assert.False(failed.VerifiedUpdated);Assert.True(failed.ReconciliationRequired);Assert.Equal("InstallError",failed.Status);Assert.Equal(unchecked((int)0x80070643),failed.HResult);Assert.Equal(1722u,failed.InstallerCode);
        var held=Assert.Single((await j.ReadAsync(default)).Attempts);Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,held.CompletionEvidence);Assert.Single(Directory.GetFiles(root,"held-*.jsonl"));Assert.False(File.Exists(Active));
        await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>c.EnsureClearAsync(a.Installed,default));Assert.Equal(7,await c.PrepareAsync(b.Installed,()=>Task.FromResult(7),default));
        var calls=0;var next=await c.ExecuteAsync(b,Target(b),()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Verified beta","Ok"));},default);Assert.True(next.VerifiedUpdated);Assert.Equal(1,calls);Assert.Single((await j.ReadAsync(default)).Attempts);
    }
    [Fact] public async Task VersionArchitectureAndChannelChangesCannotEscapeAffectedRegistration()
    {await Terminal();var read=await Journal.ReadAsync(default);var app=Request().Installed with{InstalledVersion="1.5",Architecture="arm64",Channel="preview"};Assert.False(UpdateAttemptScopePolicy.Assess(read,app).CanStart);}
    [Theory][InlineData("scope")][InlineData("view")][InlineData("other-registration")]
    public async Task KnownSeparateCopyIsNotBlockedBySharedProductName(string discriminator)
    {
        await Terminal();var original=Request().Installed;var other=discriminator switch{
            "scope"=>Request("alpha","user").Installed,
            "view"=>Request("alpha","machine","32").Installed,
            _=>Request("beta").Installed with{Name=original.Name,Publisher=original.Publisher}};
        Assert.True(UpdateAttemptScopePolicy.Assess(await Journal.ReadAsync(default),other).CanStart);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void CollectorArpViewsEstablishSeparateCopiesIncludingMergedRegistryEvidence(bool mergeRegistry)
    {
        InstalledApp Local(string token)=>Request().Installed with{Identity="product:alpha:machine",Architecture=null,
            IdentityEvidence=[new("winget-arp",$"ARP\\Machine\\{token}\\alpha","Fixture alpha","Fixture publisher","1.0","machine")]};
        var inputs=new List<InstalledApp>{Local("X86"),Local("X64")};
        if(mergeRegistry){inputs.Add(Request("alpha","machine","32").Installed with{Architecture=null});inputs.Add(Request().Installed with{Architecture=null});}
        var copies=InventoryReader.Merge(inputs);Assert.Equal(2,copies.Count);
        var old=Assert.Single(copies,x=>x.IdentityEvidence.Any(w=>w.Key==@"ARP\Machine\X86\alpha"));
        var current=Assert.Single(copies,x=>x.IdentityEvidence.Any(w=>w.Key==@"ARP\Machine\X64\alpha"));
        Assert.Equal(mergeRegistry?2:1,old.IdentityEvidence.Count);Assert.Null(old.Architecture);
        var held=new UpdateJournalAttempt(Guid.NewGuid(),old,Target(Request()),Now,Now,UpdateCompletionEvidence.NativeOperationCompleted);
        Assert.True(UpdateAttemptScopePolicy.Assess(new(UpdateJournalState.NeedsReconciliation,[held],"fixture"),current).CanStart);
    }
    [Theory][InlineData(@"ARP\Machine\unknown\alpha",null)][InlineData(@"ARP\User\X86\alpha",null)]
    [InlineData(@"ARP\Machine\X86\alpha\extra",null)][InlineData(@"ARP\Machine\X86\alpha","64")]
    public void MalformedOrContradictoryArpTupleCannotEstablishSeparateCopy(string key,string? view)
    {
        var old=Request("alpha","machine","32").Installed;
        var current=Request().Installed with{IdentityEvidence=[new("winget-arp",key,"Fixture alpha","Fixture publisher","1.0","machine",view)]};
        Assert.True(UpdateAttemptScopePolicy.PossiblySameInstance(old,current));
    }
    [Fact] public void CanonicalArpAndRegistryKeysStillReferToTheSameRegistration()
    {
        var old=Request().Installed;
        var current=old with{Identity="different-scalar",ProductCode=null,IdentityEvidence=[new("winget-arp",@"ARP\Machine\X64\alpha","Fixture alpha","Fixture publisher","1.0","machine")]};
        Assert.True(UpdateAttemptScopePolicy.PossiblySameInstance(old,current));
    }
    [Theory][InlineData(false)][InlineData(true)] public void SharedPhysicalOwnerOverridesDifferentScopeAndRegistration(bool alternateSlashes)
    {
        var old=Request().Installed;var relation=new InstalledInstanceCorrelation("copilot-migration-v1",@"C:\Fixture\owner",@"C:\Fixture\metadata","1","office","legacy",new('A',64),new('B',64),new('C',64),new('D',64));
        old=old with{InstanceCorrelation=relation};var attempt=new UpdateJournalAttempt(Guid.NewGuid(),old,Target(Request()),Now,Now,UpdateCompletionEvidence.NativeOperationCompleted);
        var read=new UpdateJournalReadResult(UpdateJournalState.NeedsReconciliation,[attempt],"fixture");var other=Request("beta","user").Installed with{InstanceCorrelation=relation with{Version="2",OwnerRoot=alternateSlashes?relation.OwnerRoot.Replace('\\','/'):relation.OwnerRoot}};
        Assert.False(UpdateAttemptScopePolicy.Assess(read,other).CanStart);
    }
    [Fact] public async Task MissingDiscriminatorForPotentiallySameCopyStaysBlocked()
    {await Terminal();var app=Request().Installed with{Scope=null,Architecture=null,IdentityEvidenceIncomplete=true};Assert.False(UpdateAttemptScopePolicy.Assess(await Journal.ReadAsync(default),app).CanStart);}
    [Theory][InlineData(false)][InlineData(true)] public async Task UnknownOrLegacyTerminalStillBlocksEveryApp(bool legacyTerminal)
    {var r=Request();var id=(await Journal.BeginAsync(r,Target(r),default)).AttemptId!.Value;if(legacyTerminal)await Journal.RecordTerminalObservationAsync(id,default);var gate=UpdateAttemptScopePolicy.Assess(await Journal.ReadAsync(default),Request("beta").Installed);Assert.False(gate.CanStart);Assert.True(gate.GlobalUncertainty);}
    [Fact] public async Task RestartAfterTypedTerminalBeforeRenameRetainsHoldAndCanBeginUnrelatedApp()
    {var id=await Terminal();var before=File.ReadAllBytes(Active);var j=Journal;var b=Request("beta");Assert.True((await j.BeginAsync(b,Target(b),default)).Recorded);Assert.Equal(before,File.ReadAllBytes(Path.Combine(root,$"held-{id:N}.jsonl")));Assert.Equal(2,(await j.ReadAsync(default)).Attempts.Count);}
    [Fact] public async Task VerifiedArchiveFindsExactHeldAttemptWithoutTouchingNewActiveBytes()
    {
        var id=await Terminal();var bytes=File.ReadAllBytes(Active);var b=Request("beta");var j=Journal;
        var next=await j.BeginAsync(b,Target(b),default);Assert.True(next.Recorded);var active=File.ReadAllBytes(Active);
        Assert.True((await j.ArchiveVerifiedAsync(id,default)).Recorded);
        Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(root,$"completed-{id:N}.jsonl")));Assert.Equal(active,File.ReadAllBytes(Active));
        Assert.False(File.Exists(Path.Combine(root,$"held-{id:N}.jsonl")));Assert.Equal(next.AttemptId,Assert.Single((await j.ReadAsync(default)).Attempts).Id);
        Assert.False((await j.ArchiveVerifiedAsync(id,default)).Recorded);Assert.Equal(active,File.ReadAllBytes(Active));
    }
    [Fact] public async Task CurrentCoordinatorCanFinalizeSuccessAfterUnrelatedBeginMovesItsTerminal()
    {
        var inner=Journal;var j=new BeginBetweenTerminalAndArchive(inner,Request("beta"));var a=Request();
        var result=await new UpdateAttemptCoordinator(j).ExecuteAsync(a,Target(a),()=>Task.FromResult(new AppUpdateResult(true,"Fixture verified","Ok")),default);
        Assert.True(result.VerifiedUpdated);Assert.False(result.ReconciliationRequired);Assert.Equal(j.NextId,Assert.Single((await inner.ReadAsync(default)).Attempts).Id);
        Assert.Single(Directory.GetFiles(root,"completed-*.jsonl"));Assert.Empty(Directory.GetFiles(root,"held-*.jsonl"));
    }
    [Fact] public async Task VerifiedHeldArchiveCollisionPreservesBothAttemptsAndOriginalDestination()
    {
        var id=await Terminal();var b=Request("beta");Assert.True((await Journal.BeginAsync(b,Target(b),default)).Recorded);
        var held=Path.Combine(root,$"held-{id:N}.jsonl");var bytes=File.ReadAllBytes(held);var active=File.ReadAllBytes(Active);
        var destination=Path.Combine(root,$"completed-{id:N}.jsonl");File.WriteAllText(destination,"preserve completed collision");
        Assert.False((await Journal.ArchiveVerifiedAsync(id,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(held));Assert.Equal(active,File.ReadAllBytes(Active));Assert.Equal("preserve completed collision",File.ReadAllText(destination));
    }
    [Fact] public async Task VerifiedHeldArchiveCannotTrustFilenameWithoutMatchingTypedTerminal()
    {
        var id=await Terminal();var b=Request("beta");Assert.True((await Journal.BeginAsync(b,Target(b),default)).Recorded);
        var wrong=Guid.NewGuid();var held=Path.Combine(root,$"held-{wrong:N}.jsonl");File.Move(Path.Combine(root,$"held-{id:N}.jsonl"),held);
        var bytes=File.ReadAllBytes(held);var active=File.ReadAllBytes(Active);
        Assert.False((await Journal.ArchiveVerifiedAsync(wrong,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(held));Assert.Equal(active,File.ReadAllBytes(Active));
    }
    [Fact] public async Task VerifiedArchiveCanFindHeldTerminalWithNoCurrentActiveSlot()
    {
        var id=await Terminal();Assert.True((await Journal.PreserveCompletedAsync(id,default)).Recorded);
        Assert.False(File.Exists(Active));Assert.True((await Journal.ArchiveVerifiedAsync(id,default)).Recorded);
        Assert.Equal(UpdateJournalState.Clear,(await Journal.ReadAsync(default)).State);Assert.True(File.Exists(Path.Combine(root,$"completed-{id:N}.jsonl")));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task VerifiedHeldArchiveRejectsLegacyOrNoMutationEvidence(bool legacy)
    {
        var id=await Terminal();var b=Request("beta");Assert.True((await Journal.BeginAsync(b,Target(b),default)).Recorded);
        var held=Path.Combine(root,$"held-{id:N}.jsonl");var text=File.ReadAllText(held);
        text=legacy?text.Replace("\"Schema\":2","\"Schema\":1").Replace(",\"CompletionEvidence\":2",""):text.Replace("\"CompletionEvidence\":2","\"CompletionEvidence\":1");
        File.WriteAllText(held,text);var bytes=File.ReadAllBytes(held);var active=File.ReadAllBytes(Active);
        Assert.False((await Journal.ArchiveVerifiedAsync(id,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(held));Assert.Equal(active,File.ReadAllBytes(Active));
    }
    private sealed class BeginBetweenTerminalAndArchive(FileUpdateAttemptJournal inner,UpdatePlanningRequest next):ICompletedUpdateAttemptJournal
    {
        public Guid? NextId;
        public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>inner.ReadAsync(ct);
        public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct)=>inner.BeginAsync(r,t,ct);
        public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>inner.RecordTerminalObservationAsync(id,ct);
        public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>inner.ArchiveVerifiedAsync(id,ct);
        public async Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct)
        {var result=await inner.RecordCompletionAsync(id,evidence,ct);var begin=await inner.BeginAsync(next,Target(next),ct);Assert.True(begin.Recorded);NextId=begin.AttemptId;return result;}
        public Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid id,CancellationToken ct)=>inner.PreserveCompletedAsync(id,ct);
    }
    [Fact] public async Task SameCopyCannotBeginWhileTypedTerminalStillUsesActiveName()
    {await Terminal();var r=Request();Assert.False((await Journal.BeginAsync(r,Target(r),default)).Recorded);Assert.True(File.Exists(Active));}
    [Fact] public async Task CorruptHeldEvidenceBlocksUnrelatedApp()
    {var id=await Terminal();Assert.True((await Journal.PreserveCompletedAsync(id,default)).Recorded);File.AppendAllText(Path.Combine(root,$"held-{id:N}.jsonl"),"broken");var j=Journal;Assert.Equal(UpdateJournalState.Unavailable,(await j.ReadAsync(default)).State);var b=Request("beta");Assert.False((await j.BeginAsync(b,Target(b),default)).Recorded);}
    [Theory][InlineData("held-not-a-guid.jsonl")][InlineData("held-00000000000000000000000000000000.jsonl")][InlineData("held-00000000000000000000000000000001.jsonl.extra")]
    public async Task UnsupportedHeldNamesCannotBeIgnored(string name)
    {Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,name),"synthetic");Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Fact] public async Task HeldFilenameMustMatchPayloadId()
    {var id=await Terminal();Assert.True((await Journal.PreserveCompletedAsync(id,default)).Recorded);File.Move(Path.Combine(root,$"held-{id:N}.jsonl"),Path.Combine(root,$"held-{Guid.NewGuid():N}.jsonl"));Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Fact] public async Task CollisionPreservesBothFilesAndCannotLaunchAnotherInstaller()
    {var id=await Terminal();var dest=Path.Combine(root,$"held-{id:N}.jsonl");File.WriteAllText(dest,"Keep this evidence");var bytes=File.ReadAllBytes(Active);Assert.False((await Journal.PreserveCompletedAsync(id,default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(Active));Assert.Equal("Keep this evidence",File.ReadAllText(dest));}
    [Fact] public async Task BoundedHeldFileCountFailsClosed()
    {Directory.CreateDirectory(root);for(var i=0;i<257;i++)File.WriteAllText(Path.Combine(root,$"held-{Guid.NewGuid():N}.jsonl"),"synthetic");Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Fact] public async Task ConcurrentUnrelatedBeginsStillOwnOnlyOneActiveSlot()
    {await Terminal();var b=Request("beta");var c=Request("gamma");var results=await Task.WhenAll(Journal.BeginAsync(b,Target(b),default),Journal.BeginAsync(c,Target(c),default));Assert.Equal(1,results.Count(x=>x.Recorded));}
    [Fact] public async Task NoMutationTerminalCanFinishBookkeepingAfterRestart()
    {var id=await Terminal(UpdateCompletionEvidence.NoMutation);var bytes=File.ReadAllBytes(Active);var a=Request();Assert.True((await Journal.BeginAsync(a,Target(a),default)).Recorded);Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(root,$"completed-{id:N}.jsonl")));}
    [Fact] public async Task OwnedCancellationBeforeDelegateDoesNotClaimMutationOrBlockNextApp()
    {using var cts=new CancellationTokenSource();var j=new CancelAfterBegin(Journal,cts);var c=new UpdateAttemptCoordinator(j);var a=Request();var calls=0;var result=await c.ExecuteAsync(a,Target(a),()=>{calls++;return Task.FromResult(Failed());},cts.Token);Assert.Equal(0,calls);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);Assert.Equal(UpdateJournalState.Clear,(await Journal.ReadAsync(default)).State);}
    [Fact] public async Task ExceptionAfterHandoffReportsUncertainAndBlocksUnrelatedApp()
    {var c=new UpdateAttemptCoordinator(Journal);var a=Request();var result=await c.ExecuteAsync(a,Target(a),()=>throw new IOException("Synthetic missing native receipt"),default);Assert.False(result.VerifiedUpdated);Assert.Equal("Uncertain",result.Status);Assert.True(result.ReconciliationRequired);Assert.Contains("may still be running",result.Message);await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>c.EnsureClearAsync(Request("beta").Installed,default));}
    [Fact] public async Task NativeCancellationWithoutTerminalReceiptRemainsGlobalUncertainty()
    {var c=new UpdateAttemptCoordinator(Journal);var a=Request();var result=await c.ExecuteAsync(a,Target(a),()=>Task.FromResult(new AppUpdateResult(false,"Cancellation reported","Cancelled")),default);Assert.Equal("Cancelled",result.Status);Assert.True(result.ReconciliationRequired);Assert.True(UpdateAttemptScopePolicy.Assess(await Journal.ReadAsync(default),Request("beta").Installed).GlobalUncertainty);}
    [Theory][InlineData(false)][InlineData(true)]
    public async Task ConfirmedQueueContinuesOnlyWhenPreviousNativeOperationIsKnownTerminal(bool uncertain)
    {
        var backend=new QueueBackend(new UpdateAttemptCoordinator(Journal),uncertain);var batch=new BatchUpdateCoordinator(backend,new Clock());
        AppRow Row(string id){var app=Request(id).Installed;return NativeScanFixture.Available(new(app,new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Fixture."+id,"2.0","stable","x64","inno",null){Scope="machine",IsApplicable=true},VersionRelation.Greater,Now,"fixture"),AppStatus.UpdateAvailable,false));}
        var preparation=await batch.PrepareAsync([Row("alpha"),Row("beta")],default);
        Assert.Equal(2,preparation.ReadyCount);
        var result=await batch.ConfirmAsync(preparation,preparation.CreateConfirmation(),new QueueProgress(),default);
        Assert.Equal(uncertain?BatchItemDisposition.Uncertain:BatchItemDisposition.Failed,result.Items[0].Disposition);
        Assert.Equal(uncertain?BatchItemDisposition.Blocked:BatchItemDisposition.Updated,result.Items[1].Disposition);
        Assert.Equal(uncertain?1:2,backend.Applied);Assert.False(batch.IsBusy);
    }
    private sealed class QueueProgress:IProgress<BatchUpdateProgress>{public void Report(BatchUpdateProgress p){}}
    private sealed class QueueBackend(UpdateAttemptCoordinator guard,bool uncertain):IAppUpdateBackend
    {
        public int Applied;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? accepted,CancellationToken ct)
            =>guard.PrepareAsync(row.Installed,()=>Task.FromResult(new AppUpdateReview(row,"Fixture publisher",[],[],false,Now)),ct);
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {
            var id=review.Row.Installed.ProductCode!;var r=Request(id);
            return guard.ExecuteAsync(r,Target(r),()=>{Applied++;if(id=="alpha"&&uncertain)throw new IOException("Missing terminal fixture receipt");return Task.FromResult(id=="alpha"?Failed():new AppUpdateResult(true,"Beta version verified","Ok"));},ct);
        }
    }

    [Fact] public async Task PackagedServiceFailurePreservesDurableTerminalAndActualFailureWithoutGlobalHold()
    {
        var request=Request();var journal=Journal;var guard=new UpdateAttemptCoordinator(journal);
        const int hr=unchecked((int)0x80073D28);
        var result=await guard.ExecuteAsync(request,Target(request),()=>Upracadabra.Platform.Windows.AppUpdates.NativeUpdateOperationRunner.RunAsync(
            _=>new(Task.FromResult(new Upracadabra.Platform.Windows.AppUpdates.NativeInstallOutcome("InstallError",hr)),()=>null,()=>throw new InvalidOperationException("Unexpected cancel")),
            _=>Task.FromResult(new AppUpdateResult(false,"Original installed version remains.","InstallError",hr)),
            new Progress<AppUpdateProgress>(),default),default);
        Assert.False(result.VerifiedUpdated);Assert.Equal(BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));
        Assert.Equal(hr,result.HResult);Assert.Contains("administrator",result.Message,StringComparison.OrdinalIgnoreCase);
        Assert.True(result.ReconciliationRequired);
        var read=await new FileUpdateAttemptJournal(root,new Clock()).ReadAsync(default);
        var attempt=Assert.Single(read.Attempts);Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,attempt.CompletionEvidence);Assert.NotNull(attempt.TerminalAt);
        Assert.False(UpdateAttemptScopePolicy.Assess(read,Request("beta").Installed).GlobalUncertainty);
        await guard.EnsureClearAsync(Request("beta").Installed,default);
        await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>guard.EnsureClearAsync(request.Installed,default));
    }

    [Fact] public async Task VerifiedNativeSuccessWithArchiveCollisionRetainsScopedCompletionProof()
    {
        var j=Journal;var c=new UpdateAttemptCoordinator(j);var a=Request();
        var result=await c.ExecuteAsync(a,Target(a),async()=>{var id=Assert.Single((await j.ReadAsync(default)).Attempts).Id;File.WriteAllText(Path.Combine(root,$"completed-{id:N}.jsonl"),"Preserve collision");return new(true,"Native version verified","Ok");},default);
        Assert.True(result.VerifiedUpdated);Assert.True(result.ReconciliationRequired);await c.EnsureClearAsync(Request("beta").Installed,default);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,Assert.Single((await j.ReadAsync(default)).Attempts).CompletionEvidence);
    }
    [Fact] public async Task NullNativeResultIsUncertainAndDoesNotEscapeTheQueueAsGenericFailure()
    {var c=new UpdateAttemptCoordinator(Journal);var a=Request();var result=await c.ExecuteAsync(a,Target(a),()=>Task.FromResult<AppUpdateResult>(null!),default);Assert.Equal("Uncertain",result.Status);Assert.True(result.ReconciliationRequired);}
    [Fact] public void InstallerReportedCancellationKeepsNativeStatusButUsesCancellationDisposition()
    {var native=new AppUpdateResult(false,"Permission declined","InstallError",unchecked((int)0x80070642),1602){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted,ReconciliationRequired=true};Assert.Equal(BatchItemDisposition.Cancelled,BatchItemOutcome.Classify(native));Assert.Equal("InstallError",native.Status);}
    [Fact] public void MissingOrUnsupportedCompletionEvidenceUsesUncertainDisposition()
    {foreach(var evidence in new[]{UpdateCompletionEvidence.Unknown,(UpdateCompletionEvidence)99}){var result=new AppUpdateResult(false,"Cancellation reported","Cancelled"){CompletionEvidence=evidence,ReconciliationRequired=true};Assert.Equal(BatchItemDisposition.Uncertain,BatchItemOutcome.Classify(result));}}
    [Fact] public void InstallerCodeIsNotInterpretedAsCancellationForAnotherNativeStatus()
    {var result=new AppUpdateResult(false,"Download failed","DownloadError",null,1602){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted,ReconciliationRequired=true};Assert.Equal(BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));}
    [Fact] public async Task OldTerminalCannotBeUpgradedByACompletionFieldOrNewSinkCall()
    {var a=Request();var j=Journal;var id=(await j.BeginAsync(a,Target(a),default)).AttemptId!.Value;await j.RecordTerminalObservationAsync(id,default);Assert.False((await j.RecordCompletionAsync(id,UpdateCompletionEvidence.NativeOperationCompleted,default)).Recorded);Assert.False((await j.PreserveCompletedAsync(id,default)).Recorded);}
    [Fact] public async Task UnversionedCompletionFieldCannotTurnLegacyTerminalIntoScopedEvidence()
    {var id=await Terminal();var text=File.ReadAllText(Active).Replace("\"Schema\":2","\"Schema\":1");File.WriteAllText(Active,text);Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Fact] public async Task OversizedHeldRecordIsUnavailable()
    {var id=await Terminal();await Journal.PreserveCompletedAsync(id,default);File.AppendAllText(Path.Combine(root,$"held-{id:N}.jsonl"),new string(' ',131073));Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Fact] public void MsixFamilyHoldFollowsVersionedRegistrationFullNameChanges()
    {
        var old=Request().Installed with{Identity="msix:FixtureFamily",ProductCode=null,PackageFamilyName="FixtureFamily",Scope="user",IdentityEvidence=[new("msix","Fixture_1_x64","Fixture","Publisher","1.0","user",FullName:"Fixture_1_x64")]};
        var current=old with{InstalledVersion="2.0",IdentityEvidence=[new("msix","Fixture_2_x64","Fixture","Publisher","2.0","user",FullName:"Fixture_2_x64")]};
        var held=new UpdateJournalAttempt(Guid.NewGuid(),old,Target(Request()),Now,Now,UpdateCompletionEvidence.NativeOperationCompleted);
        Assert.False(UpdateAttemptScopePolicy.Assess(new(UpdateJournalState.NeedsReconciliation,[held],"fixture"),current).CanStart);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task NativeSetupBeforeComInvocationCanReportDefinitiveNoMutation(bool cancelled)
    {
        using var cts=new CancellationTokenSource();if(cancelled)cts.Cancel();
        var entry=typeof(WinGetAppUpdateBackend).GetMethod("ApplyResolvedAsync",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        // Deliberately absent native inputs: a pre-cancel or setup failure must
        // return before any manager invocation; no COM object is constructed.
        var task=(Task<AppUpdateResult>)entry.Invoke(null,[null,null,new NativeProgress(),cts.Token,false])!;
        var result=await task;Assert.False(result.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);
        Assert.Equal(cancelled?"Cancelled":"NotStarted",result.Status);Assert.Contains("No installer started",result.Message);
    }
    private sealed class NativeProgress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress p){}}
    [Fact] public async Task LegacyTerminalSerializationRetainsItsExistingSchemaOneShape()
    {var a=Request();var j=Journal;var id=(await j.BeginAsync(a,Target(a),default)).AttemptId!.Value;await j.RecordTerminalObservationAsync(id,default);using var row=JsonDocument.Parse(File.ReadAllLines(Active)[1]);Assert.Equal(new[]{"Schema","Kind","Id","At"},row.RootElement.EnumerateObject().Select(x=>x.Name));}
    private sealed class CancelAfterBegin(FileUpdateAttemptJournal inner,CancellationTokenSource cts):ICompletedUpdateAttemptJournal
    {
        public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>inner.ReadAsync(ct);
        public async Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct){var result=await inner.BeginAsync(r,t,ct);cts.Cancel();return result;}
        public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>inner.RecordTerminalObservationAsync(id,ct);
        public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>inner.ArchiveVerifiedAsync(id,ct);
        public Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct)=>inner.RecordCompletionAsync(id,evidence,ct);
        public Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid id,CancellationToken ct)=>inner.PreserveCompletedAsync(id,ct);
    }
    public void Dispose(){var full=Path.GetFullPath(root);if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("Upracadabra-scoped-recovery-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe fixture cleanup");if(Directory.Exists(full))Directory.Delete(full,true);}
}
