using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
// Production supplies the commitment from the elevated process's fixed launch arguments.
public sealed class ElevationWorkerSession(Func<AppUpdateReview,IProgress<AppUpdateProgress>,CancellationToken,Task<AppUpdateResult>> execute,string expectedBatchDigest,TimeProvider? clock=null)
{
 public static readonly TimeSpan BeginTimeout=TimeSpan.FromSeconds(10),IdleTimeout=TimeSpan.FromMinutes(2);
 public async Task RunAsync(Stream channel,CancellationToken ct)
 {
  var wire=new ElevationWire(channel);Task<ElevationMessage?>? read=null;Task<AppUpdateResult>? active=null;CancellationTokenSource? cancellation=null;
  var stop=false;var disconnected=0;string? fingerprint=null;
  var shutdown=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  bool Lost()=>Volatile.Read(ref disconnected)!=0;
  void Stop(){Volatile.Write(ref stop,true);try{cancellation?.Cancel();}catch(ObjectDisposedException){}}
  void LoseTransport(){if(Interlocked.Exchange(ref disconnected,1)!=0)return;Volatile.Write(ref stop,true);try{channel.Dispose();}catch(Exception error)when(error is IOException or ObjectDisposedException){}shutdown.TrySetResult();}
  using var registration=ct.Register(LoseTransport);
  using var deadline=(clock??TimeProvider.System).CreateTimer(_=>LoseTransport(),null,BeginTimeout,Timeout.InfiniteTimeSpan);
  async Task<bool> Send(ElevationMessage message)
  {
   if(Lost())return false;
   using var writeDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(5),clock??TimeProvider.System);
   using var closeOnTimeout=writeDeadline.Token.Register(LoseTransport);
   try{await wire.SendAsync(message,writeDeadline.Token);return true;}
   catch(Exception error)when(error is IOException or ObjectDisposedException or OperationCanceledException){LoseTransport();return false;}
  }
  try
  {
   if(!ElevationBatchSeal.IsValid(expectedBatchDigest))throw new InvalidDataException("The launch batch commitment is required.");
   var first=await wire.ReadAsync(ct);if(first?.Kind!="begin"||first.Batch is not {} envelope||!ElevationBatchSeal.Matches(envelope,expectedBatchDigest))throw new InvalidDataException("The batch does not match this approved launch.");
   var authority=new ConfirmedUpdateBatch(envelope.Reviews,envelope.ConfirmedAt,envelope.Id);
   deadline.Change(IdleTimeout,Timeout.InfiniteTimeSpan);
   if(!await Send(new("ready")))return;
   while(true)
   {
    if(shutdown.Task.IsCompleted)Stop();
    if(active is null&&Volatile.Read(ref stop))break;
    read??=Lost()?null:wire.ReadAsync(CancellationToken.None);
    var waits=new List<Task>();if(read is not null)waits.Add(read);if(active is not null)waits.Add(active);if(!Volatile.Read(ref stop))waits.Add(shutdown.Task);
    if(waits.Count==0)break;await Task.WhenAny(waits);
    if(shutdown.Task.IsCompleted)Stop();
    if(read?.IsCompleted==true)
    {
     ElevationMessage? message;try{message=await read;}catch(Exception error)when(error is IOException or InvalidDataException or ObjectDisposedException){message=null;}
     read=null;
     if(message is null)LoseTransport();
     else if(message.Kind is "cancel" or "close")Stop();
     else if(message.Kind=="ping"&&!Volatile.Read(ref stop)){if(active is null)deadline.Change(IdleTimeout,Timeout.InfiniteTimeSpan);}
     else if(message.Kind=="apply"&&!Volatile.Read(ref stop)&&active is null)
     {
      AppUpdateReview review;
      try{review=authority.Claim(message.Fingerprint!);}
      catch(InvalidOperationException){await Send(new("error"){Result=new(false,"This update is outside the confirmed batch or was already attempted.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation}});Stop();continue;}
      fingerprint=message.Fingerprint;cancellation=new();if(Lost())Stop();
      if(!await Send(new("accepted"){Fingerprint=fingerprint}))continue;
      deadline.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
      var token=cancellation.Token;var targetFingerprint=fingerprint;
      active=Task.Run(async()=>
      {
       if(token.IsCancellationRequested)return new AppUpdateResult(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
       try{return await execute(review,new Forward(value=>{if(!Lost())Send(new("progress"){Fingerprint=targetFingerprint,Progress=value}).GetAwaiter().GetResult();}),token);}
       catch(Exception){return new AppUpdateResult(false,"The native update completion could not be confirmed.","Uncertain"){ReconciliationRequired=true,CompletionEvidence=UpdateCompletionEvidence.Unknown};}
      });
     }
     else Stop();
    }
    if(active?.IsCompleted==true)
    {
     var result=await active;active=null;var finished=cancellation;cancellation=null;finished?.Dispose();
     deadline.Change(IdleTimeout,Timeout.InfiniteTimeSpan);
     if(!Lost())await Send(new("result"){Fingerprint=fingerprint,Result=result});
    }
   }
   if(!Lost())await Send(new("closed"));
  }
  catch(Exception error)when(error is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException)
  {LoseTransport();Stop();if(active is not null)await active;}
  finally
  {cancellation?.Dispose();await wire.DisposeAsync();if(read is not null)try{await read;}catch(Exception error)when(error is IOException or ObjectDisposedException or OperationCanceledException){}}
 }
 private sealed class Forward(Action<AppUpdateProgress> callback):IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress value)=>callback(value);}
}
