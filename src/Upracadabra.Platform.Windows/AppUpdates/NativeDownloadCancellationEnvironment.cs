using System.Diagnostics;
using Microsoft.Management.Deployment;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates;
public sealed class NativeDownloadCancellationEnvironment:IDownloadCancellationEnvironment
{
 internal static Task<T> AwaitPrimitiveAsync<T>(NativeReadLifetime lifetime,Func<Task<T>> start,TimeSpan timeout,CancellationToken ct,params object[] owners)
  =>lifetime.TrackAsync(start,owners).WaitAsync(timeout,ct);
 public string LastReason{get;private set;}="Not checked";
 public async Task<bool> IsQuiescentAndUnchangedAsync(UpdateJournalAttempt attempt,CancellationToken ct)
 {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
  try
  {
   foreach(var name in new[]{"msiexec","setup"}){var processes=Process.GetProcessesByName(name);try{if(processes.Length>0){LastReason="Installer process present: "+name;return false;}}finally{foreach(var process in processes)process.Dispose();}}
   LastReason="Opening native installing catalog";var manager=new PackageManager();var local=manager.GetLocalPackageCatalog(LocalPackageCatalog.InstallingPackages);var connected=await AwaitPrimitiveAsync(NativeReadLifetime.Shared,()=>local.ConnectAsync().AsTask(),TimeSpan.FromSeconds(15),ct,manager,local);
   if(connected.Status!=ConnectResultStatus.Ok){LastReason="Installing catalog: "+connected.Status;return false;}LastReason="Reading native installing catalog";var found=await AwaitPrimitiveAsync(NativeReadLifetime.Shared,()=>connected.PackageCatalog.FindPackagesAsync(new FindPackagesOptions()).AsTask(),TimeSpan.FromSeconds(15),ct,manager,local,connected);
   if(found.Status!=FindPackagesResultStatus.Ok||found.Matches.Count!=0){LastReason="Installing query: "+found.Status+"; matches: "+found.Matches.Count;return false;}LastReason="Validating exact unchanged registration";
   await new NativeProductIdentityGuard().ValidateAsync(attempt.Original,attempt.Target.PackageId,ct);LastReason="No active native operation; exact registration unchanged";return true;
  }
  catch(OperationCanceledException){throw;}catch(Exception error){LastReason+="; "+error.GetType().Name+" 0x"+error.HResult.ToString("X8");return false;}
 }
}
