using Upracadabra.Core.Managers;
namespace Upracadabra.Core.AppUpdates;
// Preparation-only: consumes an independently established owner, never creates one.
public sealed class ExistingManagerObservationPlanAdapter:IUpdatePlanAdapter
{
    private readonly IManagerPackageInventoryReader reader;private readonly TimeProvider clock;
    public ExistingManagerObservationPlanAdapter(string id,UpdateAdapterKind kind,IManagerPackageInventoryReader reader,TimeProvider? timeProvider=null)
    {if((id,kind) is not (("chocolatey",UpdateAdapterKind.Chocolatey) or ("scoop",UpdateAdapterKind.Scoop)))throw new ArgumentException("Unsupported manager adapter.");Id=id;Kind=kind;this.reader=reader;clock=timeProvider??TimeProvider.System;}
    public string Id{get;}public UpdateAdapterKind Kind{get;}
    public async Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var owner=request.Ownership;var now=clock.GetUtcNow();
        if(owner.State==UpdateOwnershipState.NoSupportedManager||owner.State==UpdateOwnershipState.Managed&&owner.AdapterId!=Id)
            return new(UpdatePlanProbeState.NotOwned,"No independently established ownership for this adapter; package-name matches cannot adopt an app.");
        if(owner.State!=UpdateOwnershipState.Managed||owner.AdapterId!=Id||owner.SnapshotFingerprint!=request.SnapshotFingerprint
            ||!Fresh(owner.CheckedAt,now)||string.IsNullOrWhiteSpace(owner.PackageId))return Unknown();
        ManagerPackageInventory inventory;
        try{inventory=await reader.ReadAsync(ct);}catch(OperationCanceledException){throw;}catch(Exception){return Unknown();}
        ct.ThrowIfCancellationRequested();now=clock.GetUtcNow();
        if(inventory is null||!inventory.CompleteWithinRoot||!Fresh(inventory.ObservedAt,now)||!Fresh(owner.CheckedAt,now))return Unknown();
        var matches=inventory.Packages.Where(x=>x.ManagerId==Id&&x.PackageId.Equals(owner.PackageId,StringComparison.OrdinalIgnoreCase)&&x.Scope==request.Installed.Scope&&Fresh(x.ObservedAt,now)).Take(2).ToArray();
        if(matches.Length!=1)return Unknown();
        return new(UpdatePlanProbeState.Unavailable,"Existing manager bookkeeping is present. The original feed, product binding and latest version are not established here; no manager execution or provider takeover is authorized.");
    }
    private static bool Fresh(DateTimeOffset time,DateTimeOffset now)=>time<=now&&now-time<=TimeSpan.FromMinutes(5);
    private static UpdatePlanProbe Unknown()=>new(UpdatePlanProbeState.Indeterminate,"The existing manager association could not be checked. Keep its ownership guard; no fallback update is authorized.");
}
