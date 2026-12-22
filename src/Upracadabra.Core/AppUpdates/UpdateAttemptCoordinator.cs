using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;
// Journal state never grants consent; registered executors retain exact review checks.
public sealed class UpdateAttemptCoordinator(IVerifiedUpdateAttemptJournal journal,IUpdateAttemptRecovery? recovery=null)
{
    public Task EnsureClearAsync(CancellationToken ct)=>Ensure(null,ct);
    public Task EnsureClearAsync(InstalledApp app,CancellationToken ct)=>Ensure(app,ct);
    public Task EnsureCanPrepareAsync(InstalledApp app,CancellationToken ct)=>Ensure(app,ct,true);
    private async Task Ensure(InstalledApp? app,CancellationToken ct,bool preparationOnly=false)
    {
        ct.ThrowIfCancellationRequested();UpdateAttemptGate gate;
        try{var read=await journal.ReadAsync(ct);if(recovery is not null&&read.State==UpdateJournalState.NeedsReconciliation&&await recovery.TryRecoverAsync(read,ct))read=await journal.ReadAsync(ct);gate=UpdateAttemptScopePolicy.Assess(read,app);ct.ThrowIfCancellationRequested();}
        catch(OperationCanceledException){throw;}catch(Exception){throw Blocked(true);}
        if(!gate.CanStart&&!(preparationOnly&&!gate.GlobalUncertainty))throw Blocked(gate.GlobalUncertainty);
    }
    public Task<T> PrepareAsync<T>(Func<Task<T>> prepare,CancellationToken ct)=>Prepare(null,prepare,ct);
    public Task<T> PrepareAsync<T>(InstalledApp app,Func<Task<T>> prepare,CancellationToken ct)=>Prepare(app,prepare,ct);
    private async Task<T> Prepare<T>(InstalledApp? app,Func<Task<T>> prepare,CancellationToken ct)
    {await Ensure(app,ct,true);T value;try{value=await prepare();}catch(OperationCanceledException){throw;}catch(Exception){await Ensure(app,ct,true);throw;}await Ensure(app,ct,true);return value;}
    public async Task<AppUpdateResult> ExecuteAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,Func<Task<AppUpdateResult>> handoff,CancellationToken ct)
    {
        UpdateJournalWriteResult begin;
        // This catch ends before handoff: cancellation here proves no executor ran.
        try
        {
            var gate=UpdateAttemptScopePolicy.Assess(await journal.ReadAsync(ct),request.Installed);
            if(!gate.CanStart&&!gate.GlobalUncertainty&&journal is IFreshNativeRetryJournal retry)
                await retry.ArchiveForFreshNativeRetryAsync(request,target,ct);
            await Ensure(request.Installed,ct);
            try{begin=await journal.BeginAsync(request,target,ct);}catch(OperationCanceledException){throw;}catch(Exception){throw Blocked(true);}
        }
        catch(OperationCanceledException){return new(false,"Cancelled before start. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        if(!begin.Recorded||begin.AttemptId is not { } id)throw new AppUpdatePreparationException(new(AppUpdatePreparationStage.Reconciliation,
            "Couldn’t save the update record. No installer started.",begin.Reason,UpdateErrorOrigin.ManagedPolicy,null,null,[]));
        AppUpdateResult result;
        if(ct.IsCancellationRequested)result=new(false,"Cancelled before start. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        else
        {
            try{result=await handoff();}
            catch(Exception error)
            {return new(false,"The update's completion could not be confirmed. An update may still be running. Wait before starting another.",error is OperationCanceledException?"Cancelled":"Uncertain",error.HResult){ReconciliationRequired=true};}
        }
        if(result is null)return new(false,"The update's completion could not be confirmed. An update may still be running. Wait before starting another.","Uncertain"){ReconciliationRequired=true};
        result=result with{AttemptId=id,AttemptSnapshotFingerprint=request.SnapshotFingerprint};
        if(result.VerifiedUpdated)result=result with{CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
        try
        {
            if(result.VerifiedUpdated)
            {
                var terminal=await RecordCompletion(id,result);
                if(terminal.Recorded&&terminal.AttemptId==id){var archived=await journal.ArchiveVerifiedAsync(id,CancellationToken.None);if(archived.Recorded&&archived.AttemptId==id)return result;}
            }
            else if(result.CompletionEvidence is UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted
                &&journal is ICompletedUpdateAttemptJournal completed)
            {
                var terminal=await RecordCompletion(id,result);
                if(terminal.Recorded&&terminal.AttemptId==id)
                {
                    var saved=await completed.PreserveCompletedAsync(id,CancellationToken.None);
                    if(saved.Recorded&&saved.AttemptId==id)
                        return result.CompletionEvidence==UpdateCompletionEvidence.NoMutation?result
                            :result with{ReconciliationRequired=true,Message=result.Status=="PendingRegistration"||result.RestartReported?result.Message:result.Message+" Check this app before trying its update again."};
                }
            }
            else await journal.RecordTerminalObservationAsync(id,CancellationToken.None);
        }
        catch(Exception){/* Preserve the truthful result and durable unresolved evidence. */}
        var caution=result.CompletionEvidence is UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted
            ?" The attempt record could not be finalized. Check it before another update."
            :" Completion or its record needs checking. An update may still be running. Wait before starting another.";
        return result with{ReconciliationRequired=true,Message=result.Message+caution};
    }
    private Task<UpdateJournalWriteResult> RecordCompletion(Guid id,AppUpdateResult result)
        =>journal is INativeOutcomeUpdateAttemptJournal native&&result.NativeStatus is {} status
            ?native.RecordNativeCompletionAsync(id,result.CompletionEvidence,new(status,result.HResult,result.InstallerCode,result.RestartReported),CancellationToken.None)
            :journal is ICompletedUpdateAttemptJournal completed?completed.RecordCompletionAsync(id,result.CompletionEvidence,CancellationToken.None)
            :journal.RecordTerminalObservationAsync(id,CancellationToken.None);
    private static AppUpdatePreparationException Blocked(bool global)=>new(new(AppUpdatePreparationStage.Reconciliation,
        global?"An update may still be running. Wait before starting another.":"Check this app before trying its update again.",
        global?"An unresolved or unavailable attempt journal blocks further installers.":"A completed but unverified attempt affects this installation; fresh inventory alone does not clear it.",UpdateErrorOrigin.ManagedPolicy,null,null,[]));
}
