using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
namespace Upracadabra.Platform.Windows.AppUpdates;
public sealed class WindowsDependencyWorker
{
 private readonly Func<ConfirmedUpdateBatch,CancellationToken,Task<IElevatedUpdateSession>> launch;
 private readonly Action releaseWrappers;
 public WindowsDependencyWorker():this(new WindowsElevationLauncher().LaunchDependencyAsync,ReleaseWrappers){}
 internal WindowsDependencyWorker(Func<ConfirmedUpdateBatch,CancellationToken,Task<IElevatedUpdateSession>> launch,Action releaseWrappers){this.launch=launch;this.releaseWrappers=releaseWrappers;}
 internal static void ReleaseWrappers(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
 public async Task<DependencyWorkerResult> RunAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
 {
  // Parent scan wrappers are unreachable only after the real lifetime gate drained.
  // Collection helps release wrappers; it is never registration or server-exit proof.
  releaseWrappers();
  IElevatedUpdateSession session;
  try{session=await launch(new ConfirmedUpdateBatch([review]),ct);}
  catch(Exception error)when(error is TimeoutException or WorkerExitUnconfirmedException){return new(new(false,"The dependency helper exit is unconfirmed. Native checks remain paused.","Uncertain",error.HResult){ReconciliationRequired=true},false);}
  catch(OperationCanceledException){return new(new(false,"Cancelled before dependency dispatch. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation},true);}
  catch(Exception error){return new(new(false,"The dependency helper could not start. No installer started.","NotStarted",error.HResult){CompletionEvidence=UpdateCompletionEvidence.NoMutation},true);}
  AppUpdateResult result;
  try{result=await session.ApplyAsync(review.Fingerprint,progress,ct);}
  catch(Exception error){result=new(false,"The dependency operation completion is unknown.","Uncertain",error.HResult){ReconciliationRequired=true};}
  try{await session.DisposeAsync();}
  catch(Exception){return new(result,false);}
  releaseWrappers();
  return new(result,true);
 }
}
