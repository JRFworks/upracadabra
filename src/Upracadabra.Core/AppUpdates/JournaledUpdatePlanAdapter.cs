namespace Upracadabra.Core.AppUpdates;
// Read-only safety gate. Journal records and planner candidates are not execution receipts.
public sealed class JournaledUpdatePlanAdapter:IUpdatePlanAdapter
{
    private readonly IUpdatePlanAdapter inner;private readonly IUpdateAttemptJournal journal;
    public JournaledUpdatePlanAdapter(IUpdatePlanAdapter inner,IUpdateAttemptJournal journal)
    {this.inner=inner;this.journal=journal;Id=inner.Id;Kind=inner.Kind;}
    public string Id {get;} public UpdateAdapterKind Kind {get;}
    public async Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(!await Clear(request.Installed,cancellationToken))return Blocked();
        UpdatePlanProbe probe;
        try{probe=await inner.PreparePlanAsync(request,cancellationToken);}
        catch(OperationCanceledException){throw;}
        catch(Exception){probe=new(UpdatePlanProbeState.Failed,"Read-only preparation failed.");}
        cancellationToken.ThrowIfCancellationRequested();
        if(!await Clear(request.Installed,cancellationToken))return Blocked();
        return probe is not null && Enum.IsDefined(probe.State)?probe:Blocked();
    }
    private async Task<bool> Clear(Upracadabra.Core.Inventory.InstalledApp app,CancellationToken ct)
    {
        try{var result=await journal.ReadAsync(ct);ct.ThrowIfCancellationRequested();return UpdateAttemptScopePolicy.Assess(result,app).CanStart;}
        catch(OperationCanceledException){throw;}
        catch(Exception){return false;}
    }
    private static UpdatePlanProbe Blocked()=>new(UpdatePlanProbeState.Indeterminate,"A previous update attempt or its journal needs reconciliation before another route can be prepared.");
}
