namespace Upracadabra.Core.AppUpdates;
public sealed record DependencyWorkerResult(AppUpdateResult Result,bool ExitObserved);
public interface IDependencyBatchBoundary { Task DrainDependencyWorkersAsync(); }
public sealed class DependencyUpdateFlow(NativeReadLifetime reads,Func<Task> drainEarlier,
 Func<AppUpdateReview,IProgress<AppUpdateProgress>,CancellationToken,Task<DependencyWorkerResult>> worker,
 Func<UpdaterDependencyTarget,CancellationToken,Task<IReadOnlyList<DependencyRegistration>>> registrations,string userSid,
 int pollCount=20,TimeSpan? pollInterval=null)
{
 public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
 {
  var release=review.Row.Catalog.Latest;
  var target=UpdaterDependencyPolicy.Bind(review.Row.Installed,release?.SourceId,release?.PackageId,release?.Version)
   ??throw new InvalidOperationException("This updater dependency has no reviewed OS identity mapping. No installer started.");
  try
  {
   ct.ThrowIfCancellationRequested();await drainEarlier();
   if(!await reads.QuiesceAsync(TimeSpan.FromSeconds(30),ct)){reads.Resume();return NoStart("Native catalog work is still finishing. Try again after it completes.");}
   ct.ThrowIfCancellationRequested();
  }
  catch(OperationCanceledException){reads.Resume();return NoStart("Cancelled before start. No installer started.") with{Status="Cancelled"};}
  catch(Exception){reads.Resume();return NoStart("An earlier update helper has not confirmed its exit. No installer started.");}
  DependencyWorkerResult completed;
  try{completed=await worker(review,progress,ct);}catch(Exception error){return Unknown() with{HResult=error.HResult};}
  if(!completed.ExitObserved)return Unknown() with{HResult=completed.Result.HResult,InstallerCode=completed.Result.InstallerCode,RestartReported=completed.Result.RestartReported,NativeStatus=completed.Result.NativeStatus??completed.Result.Status};
  var result=completed.Result with{NativeStatus=completed.Result.NativeStatus??completed.Result.Status};
  if(result.CompletionEvidence==UpdateCompletionEvidence.NoMutation){reads.Resume();return result;}
  if(result.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted)return Unknown();
  if(!UpdaterDependencyPolicy.SupportsActivationWait(result.NativeStatus,result.HResult,result.InstallerCode)){reads.Resume();return result;}
  progress.Report(new(AppUpdatePhase.PostInstall));
  for(var count=0;count<Math.Clamp(pollCount,1,60);count++)
  {
   try{if(UpdaterDependencyPolicy.Activated(target,userSid,await registrations(target,CancellationToken.None)))
   {reads.Resume();return result with{VerifiedUpdated=true,Status="Ok",Message="App Installer is updated and active in Windows.",ReconciliationRequired=false};}}
   catch(Exception){/* OS proof unavailable: preserve the known-ended attempt. */}
   if(count+1<pollCount)await Task.Delay(pollInterval??TimeSpan.FromSeconds(1));
  }
  return result with{VerifiedUpdated=false,Status="PendingRegistration",Message="App Installer finished its update and is waiting for App Installer registration. Another app may still be using it. Upracadabra will check automatically.",ReconciliationRequired=true};
 }
 private static AppUpdateResult NoStart(string message)=>new(false,message,"NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
 private static AppUpdateResult Unknown()=>new(false,"The dependency helper's completion or exit is unconfirmed. Native checks remain paused.","Uncertain"){ReconciliationRequired=true,CompletionEvidence=UpdateCompletionEvidence.Unknown};
}
