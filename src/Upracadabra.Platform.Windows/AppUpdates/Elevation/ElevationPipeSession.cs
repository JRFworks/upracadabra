using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public sealed class ElevationPipeSession:IElevatedUpdateSession
{
 private readonly ElevationWire wire;private readonly SemaphoreSlim serial=new(1,1);private bool stopped,closed,remoteClosing;
 private ElevationPipeSession(ElevationWire value)=>wire=value;
 public static async Task<ElevationPipeSession> ConnectAsync(Stream channel,ConfirmedUpdateBatch batch,CancellationToken ct)
 {
  var wire=new ElevationWire(channel);
  try{await wire.SendAsync(new("begin"){Batch=ElevationBatchSeal.Envelope(batch)},ct);var ready=await wire.ReadAsync(ct);if(ready?.Kind!="ready")throw new IOException("The update helper did not accept the confirmed batch.");return new(wire);}
  catch{await wire.DisposeAsync();throw;}
 }
 public async Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct)
 {
  await serial.WaitAsync(CancellationToken.None);
  try
  {
   if(closed||stopped||ct.IsCancellationRequested){stopped|=ct.IsCancellationRequested;return NoStart();}
   var sent=false;var accepted=false;
   try
   {
    // Once this write begins, a missing receipt can no longer prove no mutation.
    sent=true;await wire.SendAsync(new("apply"){Fingerprint=fingerprint});
    var signal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var registration=ct.Register(()=>signal.TrySetResult());var cancelSent=false;
    Task<ElevationMessage?>? read=null;
    while(true)
    {
     read??=wire.ReadAsync(CancellationToken.None);
     if(!cancelSent&&await Task.WhenAny(read,signal.Task)==signal.Task){cancelSent=true;stopped=true;remoteClosing=true;await wire.SendAsync(new("cancel"));}
     var message=await read;read=null;
     if(message is null)return Uncertain();
     if(message.Kind=="accepted"&&message.Fingerprint==fingerprint){accepted=true;continue;}
     if(message.Kind=="progress"&&message.Fingerprint==fingerprint){progress.Report(message.Progress!);continue;}
     if(message.Kind=="result"&&message.Fingerprint==fingerprint){stopped|=ct.IsCancellationRequested;return message.Result!;}
     if(message.Kind=="error"&&!accepted&&message.Result?.CompletionEvidence==UpdateCompletionEvidence.NoMutation){stopped=true;remoteClosing=true;return message.Result;}
     return Uncertain();
    }
   }
   catch(Exception error)when(error is IOException or InvalidDataException or ObjectDisposedException){stopped=true;return sent?Uncertain():NoStart();}
  }
  finally{serial.Release();}
 }
 private static AppUpdateResult NoStart()=>new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
 private static AppUpdateResult Uncertain()=>new(false,"The update helper disconnected. This update's completion needs checking.","Uncertain"){ReconciliationRequired=true,CompletionEvidence=UpdateCompletionEvidence.Unknown};
 public async Task KeepAliveAsync(CancellationToken ct)
 {
  if(closed||stopped)return;
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(2));
  try{await wire.SendAsync(new("ping"),deadline.Token);}
  catch(Exception error)when(error is IOException or ObjectDisposedException or OperationCanceledException){await wire.DisposeAsync();throw;}
 }
 public async ValueTask DisposeAsync()
 {
  await serial.WaitAsync(CancellationToken.None);
  try{if(closed)return;closed=true;try{if(!remoteClosing)await wire.SendAsync(new("close")).WaitAsync(TimeSpan.FromSeconds(3));await wire.ReadAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));}catch(Exception error)when(error is IOException or InvalidDataException or ObjectDisposedException or TimeoutException){}finally{await wire.DisposeAsync();}}
  finally{serial.Release();}
 }
}
