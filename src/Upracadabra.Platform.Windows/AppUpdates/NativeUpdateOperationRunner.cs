using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates;

public sealed record NativeInstallOutcome(string Status,int? HResult=null,uint InstallerCode=0,bool RebootRequired=false);
// The native boundary is injectable; both production and controlled lifecycle tests use this runner.
public sealed record NativeInstallOperation(Task<NativeInstallOutcome> Completion,Func<Task<NativeInstallOutcome>?> ObserveCompletion,Action Cancel);
public static class NativeUpdateOperationRunner
{
 public static async Task<AppUpdateResult> RunAsync(Func<Action<AppUpdateProgress>,NativeInstallOperation> start,
  Func<NativeInstallOutcome,Task<AppUpdateResult>> verify,IProgress<AppUpdateProgress> progress,CancellationToken ct,bool deferVerification=false)
 {
  if(ct.IsCancellationRequested)return NoStart();
  NativeInstallOperation? operation=null;Task<NativeInstallOutcome>? observer=null;var gate=new object();var phase=AppUpdatePhase.Queued;var installationSeen=false;var cancelSent=false;
  void RequestCancellation()
  {
   NativeInstallOperation? current;
   lock(gate)
   {
    if(cancelSent||installationSeen||phase is not (AppUpdatePhase.Queued or AppUpdatePhase.Downloading)||(current=operation) is null)return;
    try{observer??=current.ObserveCompletion();}catch{return;}
    // Never cancel the only completion channel. A later progress event can retry attaching the observer.
    if(observer is null)return;cancelSent=true;
   }
   try{current.Cancel();}catch{/* Still await the independent terminal receipt. */}
  }
  void Report(AppUpdateProgress value){lock(gate){phase=value.Phase;if(value.Phase is AppUpdatePhase.Installing or AppUpdatePhase.PostInstall)installationSeen=true;}progress.Report(value);if(ct.IsCancellationRequested)RequestCancellation();}
  try{operation=start(Report);}catch(Exception error){return Uncertain(error);}
  using var cancellation=ct.Register(RequestCancellation);
  NativeInstallOutcome result;
  try{result=await operation.Completion;}
  catch(OperationCanceledException error)
  {
   Task<NativeInstallOutcome>? terminal;lock(gate)terminal=observer;
   if(terminal is null)return Uncertain(error);
   try{result=await terminal;}catch(Exception observerError){return Uncertain(observerError);}
  }
  catch(Exception error){return Uncertain(error);}
  var cancelled=result.HResult is unchecked((int)0x800704C7) or unchecked((int)0x80004004) or unchecked((int)0x80070642)||result.InstallerCode is 1223 or 1602;
  if(deferVerification&&result.Status=="Ok"&&!cancelled)return new(false,"Native dependency operation ended; App Installer registration is not yet verified.",result.Status,result.HResult,result.InstallerCode,result.RebootRequired)
   {NativeStatus=result.Status,CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
  if(!deferVerification&&result.Status is ("Ok" or "InstallError"))
  {
   AppUpdateResult observed;
   try{observed=await verify(result);}
   catch(Exception error){observed=new(false,"The installed version could not be verified. Refresh to check again.","VerificationFailed",result.HResult,result.InstallerCode,result.RebootRequired,AppUpdatePreparationFailure.FromException(error,AppUpdatePreparationStage.PostVerification));}
   if(observed.VerifiedUpdated||result.Status=="Ok"&&!cancelled)return observed with{
       // Keep the installer's outcome separate from a possibly late registration.
       NativeStatus=result.Status,
       Status=!observed.VerifiedUpdated&&observed.Status=="Ok"?"VerificationFailed":observed.Status,
       CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
  }
  return new(false,cancelled?(result.Status=="DownloadError"?"Update canceled. No installer started.":"The installer finished after cancellation was requested. Check the app before retrying."):((result.HResult==unchecked((int)0x80073D28)||result.InstallerCode==0x80073D28u)?"Windows requires administrator approval for this update. The installed version was not verified as updated.":"The update could not finish."),cancelled?"Cancelled":result.Status,result.HResult,result.InstallerCode,result.RebootRequired)
   {NativeStatus=deferVerification?result.Status:null,CompletionEvidence=result.Status=="DownloadError"?UpdateCompletionEvidence.NoMutation:UpdateCompletionEvidence.NativeOperationCompleted};
 }
 private static AppUpdateResult NoStart()=>new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
 private static AppUpdateResult Uncertain(Exception error)=>new(false,"The operation's completion is not confirmed. An installer may still be running.",error is OperationCanceledException?"Cancelled":"Uncertain",error.HResult){ReconciliationRequired=true};
}
