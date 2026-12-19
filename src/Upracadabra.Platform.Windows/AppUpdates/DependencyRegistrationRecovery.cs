using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Platform.Windows.AppUpdates;
// Only this operation-specific recovery can mint an OS activation proof. No UI archive API.
internal sealed record DependencyActivationProof(Guid AttemptId,string OriginalHash,string SnapshotFingerprint,
 DateTimeOffset TerminalAt,UpdaterDependencyTarget Target,string UserSid,DependencyRegistration Registration,DateTimeOffset CheckedAt);
public sealed class DependencyRegistrationRecovery:IDependencyReconciliation,IUpdateAttemptRecovery
{
 private readonly FileUpdateAttemptJournal journal;private readonly NativeReadLifetime reads;
 private readonly Func<UpdaterDependencyTarget,CancellationToken,Task<IReadOnlyList<DependencyRegistration>>> registrations;private readonly string userSid;
 private readonly SemaphoreSlim serial=new(1,1);private bool ownsPause,wrappersReleased;
 public DependencyRegistrationRecovery(FileUpdateAttemptJournal journal,NativeReadLifetime reads,Func<UpdaterDependencyTarget,CancellationToken,Task<IReadOnlyList<DependencyRegistration>>> registrations,string userSid)
 {this.journal=journal;this.reads=reads;this.registrations=registrations;this.userSid=userSid;}
 internal static UpdaterDependencyTarget? Bind(UpdateJournalAttempt attempt)
 {
  var target=attempt.Target;
  if(attempt.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted||attempt.TerminalAt is null
   ||target.AdapterId!="winget"||target.ExecutionAuthority!=UpdateExecutionAuthority.NativeInstalledBinding||target.VendorReceipt is not null
   ||target.Goal.VersionKind!=UpdateVersionKind.NativePackage||target.Goal.ProductId!=target.PackageId||target.Goal.Version!=target.PackageVersion
   ||target.Goal.Channel!=""||target.Scope!=attempt.Original.Scope||target.Architecture!=attempt.Original.Architecture
   ||target.SnapshotFingerprint!=UpdatePlanningRequest.Fingerprint(attempt.Original))return null;
  return UpdaterDependencyPolicy.Bind(attempt.Original,target.SourceId,target.PackageId,target.PackageVersion);
 }
 private static bool RequiresNativePause(UpdateJournalAttempt attempt)=>attempt.CompletionEvidence==UpdateCompletionEvidence.Unknown
  ||attempt.NativeOutcome is {} outcome&&UpdaterDependencyPolicy.SupportsActivationWait(outcome.Status,outcome.HResult,outcome.InstallerCode)&&Bind(attempt) is not null;
 private void ReleasePause(){if(ownsPause){reads.Resume();ownsPause=false;wrappersReleased=false;}}
 public async Task<DependencyReconciliationState> CheckAsync(CancellationToken ct)
 {
  await serial.WaitAsync(ct);var retainPause=true;
  try
  {
   var read=await journal.ReadAsync(ct);var activated=new List<DependencyActivation>();
   if(read.State==UpdateJournalState.Unavailable)return new(reads.Paused,"The update record is unavailable; App Installer registration cannot be reconciled.",[]);
   var dependencies=read.Attempts.Where(x=>UpdaterDependencyPolicy.IsDependency(x.Original,x.Target.SourceId,x.Target.PackageId)).ToArray();
   if(dependencies.Length==0){ReleasePause();return new(reads.Paused,reads.Paused?"Native checks are paused while the dependency operation finishes.":"",[]);}
   retainPause=dependencies.Any(RequiresNativePause);ownsPause=true;
   if(!await reads.QuiesceAsync(TimeSpan.FromSeconds(5),ct)){if(!retainPause)ReleasePause();return new(reads.Paused,"Existing native checks are still finishing; the completed attempt remains held.",[]);}
   if(!wrappersReleased){WindowsDependencyWorker.ReleaseWrappers();wrappersReleased=true;}
   foreach(var attempt in dependencies)
   {
    ct.ThrowIfCancellationRequested();var target=Bind(attempt);if(target is null)continue;
    var originalHash=await journal.ReadDependencyHashAsync(attempt,ct);if(originalHash is null)continue;
    IReadOnlyList<DependencyRegistration> observed;
    try{observed=await registrations(target,ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}catch(Exception){continue;}
    if(!UpdaterDependencyPolicy.Activated(target,userSid,observed))continue;
    var registration=observed.Single(x=>x.Family.Equals(target.Family,StringComparison.OrdinalIgnoreCase));
    var proof=new DependencyActivationProof(attempt.Id,originalHash,target.OriginalFingerprint,attempt.TerminalAt!.Value,target,userSid,registration,DateTimeOffset.UtcNow);
    if((await journal.ArchiveDependencyActivationAsync(proof,ct)).Recorded)activated.Add(new(attempt.Id,target.OriginalFingerprint,attempt.Target.PackageVersion,target.Version));
   }
   var remaining=await journal.ReadAsync(ct);
   var retained=remaining.Attempts.Where(x=>UpdaterDependencyPolicy.IsDependency(x.Original,x.Target.SourceId,x.Target.PackageId)).ToArray();
   retainPause=remaining.State==UpdateJournalState.Unavailable||retained.Any(RequiresNativePause);
   if(!retainPause)ReleasePause();
   var message=remaining.State==UpdateJournalState.Unavailable?"The update record is unavailable; App Installer registration cannot be reconciled."
    :retained.Any(x=>x.CompletionEvidence==UpdateCompletionEvidence.Unknown)?"App Installer completion is unconfirmed. Native checks remain paused."
    :retainPause?"App Installer is waiting for verified App Installer registration. Native checks are paused; automatic checks continue. Other apps and official pages remain available."
    :retained.Length>0?"App Installer was not verified updated. Its completed attempt remains held; native checks are available.":"App Installer is active in Windows.";
   return new(reads.Paused,message,activated);
  }
  finally{if(!retainPause)ReleasePause();serial.Release();}
 }
 public async Task<bool> TryRecoverAsync(UpdateJournalReadResult read,CancellationToken ct)=>(await CheckAsync(ct)).Activated.Count>0;
}
