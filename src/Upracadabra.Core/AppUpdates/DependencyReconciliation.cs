namespace Upracadabra.Core.AppUpdates;
public sealed record DependencyActivation(Guid AttemptId,string SnapshotFingerprint,string PackageVersion,string OsVersion);
public sealed record DependencyReconciliationState(bool NativeReadsPaused,string Message,IReadOnlyList<DependencyActivation> Activated);
public interface IDependencyReconciliation
{Task<DependencyReconciliationState> CheckAsync(CancellationToken ct);}

public static class DependencyResultReconciliation
{
 public static BatchUpdateResult Apply(BatchUpdateResult current,DependencyActivation activation)
 {
  var changed=false;var items=current.Items.Select(item=>
  {
   if(item.NativeResult is not {Status:"PendingRegistration",CompletionEvidence:UpdateCompletionEvidence.NativeOperationCompleted} result
    ||result.AttemptId!=activation.AttemptId||result.AttemptSnapshotFingerprint!=activation.SnapshotFingerprint
    ||activation.OsVersion!="1.29.380.0"||activation.PackageVersion!="1.29.380"
    ||item.Row.Catalog.Latest?.PackageId!=UpdaterDependencyPolicy.Package||item.Row.Catalog.Latest.Version!=activation.PackageVersion)return item;
   changed=true;var updated=result with{VerifiedUpdated=true,Status="Ok",Message="App Installer is updated and active in Windows.",ReconciliationRequired=false};
   return item with{Disposition=BatchItemDisposition.Updated,NativeResult=updated,Message=updated.Message};
  }).ToArray();return changed?current with{Items=items}:current;
 }
}
