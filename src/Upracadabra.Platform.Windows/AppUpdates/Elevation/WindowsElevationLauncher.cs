using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public sealed class WindowsElevationLauncher
{
 public static ProcessStartInfo CreateStartInfo(ElevationPeerFacts parent,Guid pipeId,string batchDigest)
 {
  if(parent.Elevated||!parent.ProtectedImage||parent.ProcessId<=0||parent.CreatedUtcTicks<=0||pipeId==Guid.Empty||!ElevationBatchSeal.IsValid(batchDigest))
   throw new ElevationIdentityException("Administrator approval requires the installed app in Program Files. Reinstall with Setup and reopen Upracadabra normally.");
  var info=new ProcessStartInfo(parent.ImagePath){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(parent.ImagePath)!};
  foreach(var value in new[]{"--native-elevated-batch",pipeId.ToString("N"),parent.ProcessId.ToString(CultureInfo.InvariantCulture),parent.CreatedUtcTicks.ToString(CultureInfo.InvariantCulture),batchDigest})info.ArgumentList.Add(value);
  return info;
 }
 public Task<IElevatedUpdateSession> LaunchAsync(ConfirmedUpdateBatch batch,CancellationToken ct)=>LaunchCoreAsync(batch,ct,false);
 public Task<IElevatedUpdateSession> LaunchDependencyAsync(ConfirmedUpdateBatch batch,CancellationToken ct)=>LaunchCoreAsync(batch,ct,true);
 private async Task<IElevatedUpdateSession> LaunchCoreAsync(ConfirmedUpdateBatch batch,CancellationToken ct,bool dependency)
 {
  ct.ThrowIfCancellationRequested();var parent=WindowsProcessIdentity.Capture(Environment.ProcessId);var pipeId=Guid.NewGuid();ProcessStartInfo info;
  try{info=CreateStartInfo(parent,pipeId,ElevationBatchSeal.Digest(batch));if(dependency){
    if(batch.Reviews.Count!=1||batch.Reviews[0].RequiresAdministratorApproval||UpdaterDependencyPolicy.Bind(batch.Reviews[0].Row.Installed,batch.Reviews[0].Row.Catalog.Latest?.SourceId,batch.Reviews[0].Row.Catalog.Latest?.PackageId,batch.Reviews[0].Row.Catalog.Latest?.Version) is null)throw new ElevationIdentityException("Exact dependency review required.");
    info.UseShellExecute=false;info.Verb="";info.CreateNoWindow=true;info.ArgumentList[0]="--native-dependency-worker";}}catch(ElevationIdentityException error){throw new ElevationLaunchFailureException(error.Message);}
  var pipe=ElevationLocalPipe.Create(pipeId,parent.UserSid);Process? child=null;
  try
  {
   // Do not abandon a pending UAC decision: no native operation can start before the later apply message.
   try{child=await Task.Run(()=>Process.Start(info))??throw new ElevationLaunchFailureException("The update helper could not start. No installer started.");}
   catch(Win32Exception error)when(error.NativeErrorCode==1223){throw new ElevationLaunchRefusedException();}
   OwnedWorkerLifetime.Shared.Track(child.WaitForExitAsync(CancellationToken.None));
   ct.ThrowIfCancellationRequested();
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(20));
   var connected=pipe.WaitForConnectionAsync(deadline.Token);var exited=child.WaitForExitAsync(CancellationToken.None);
   if(await Task.WhenAny(connected,exited)==exited&&!pipe.IsConnected)throw ExitFailure(child.ExitCode);
   await connected;
   var peer=WindowsProcessIdentity.Capture(ElevationLocalPipe.ClientPid(pipe));
   // Match the actual ShellExecute process handle, not a claimed PID/name from a message.
   if(dependency)ElevationPeerPolicy.RequireDependencyWorker(peer,child.Id,child.StartTime.ToUniversalTime().Ticks,parent);else ElevationPeerPolicy.RequireWorker(peer,child.Id,child.StartTime.ToUniversalTime().Ticks,parent);
   var channel=await ElevationPipeSession.ConnectAsync(pipe,batch,deadline.Token);
   return new OwnedSession(channel,child);
  }
  catch
  {
   await pipe.DisposeAsync();if(child is not null)await ReleaseProcessAsync(child);throw;
  }
 }
 private static ElevationLaunchFailureException ExitFailure(int code)=>new(code==41
  ?"Administrator approval used a different Windows account. This update was not started."
  :"The installed update helper could not be authenticated or started. No installer started.");
 private static async Task ReleaseProcessAsync(Process process)
 {try{await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));}
  catch(Exception error){_ = DisposeAfterExitAsync(process);throw new WorkerExitUnconfirmedException(error);}process.Dispose();}
 private static async Task DisposeAfterExitAsync(Process process){try{await process.WaitForExitAsync(CancellationToken.None);}catch(InvalidOperationException){}finally{process.Dispose();}}
 private sealed class OwnedSession:IElevatedUpdateSession
 {
  private readonly ElevationPipeSession channel;private readonly Process process;private readonly CancellationTokenSource stop=new();private readonly Task heartbeat;
  public OwnedSession(ElevationPipeSession value,Process child){channel=value;process=child;heartbeat=KeepAliveAsync();}
  private async Task KeepAliveAsync(){try{while(true){await Task.Delay(TimeSpan.FromSeconds(30),stop.Token);await channel.KeepAliveAsync(stop.Token);}}catch(Exception error)when(error is OperationCanceledException or IOException or ObjectDisposedException){}}
  public Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct)
  {
   if(process.HasExited)return Task.FromResult(new AppUpdateResult(false,"The temporary update approval ended. Review the remaining updates again.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true});
   return channel.ApplyAsync(fingerprint,progress,ct);
  }
  public async ValueTask DisposeAsync(){stop.Cancel();try{await heartbeat;await channel.DisposeAsync();}finally{stop.Dispose();await ReleaseProcessAsync(process);}}
 }
}
