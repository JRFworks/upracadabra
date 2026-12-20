namespace Upracadabra.Core.AppUpdates;
public sealed class ElevationBatchSession(ConfirmedUpdateBatch batch,Func<ConfirmedUpdateBatch,IProgress<AppUpdateProgress>,CancellationToken,Task<IElevatedUpdateSession>> launch):IAsyncDisposable
{
 public ElevationBatchSession(ConfirmedUpdateBatch batch,Func<ConfirmedUpdateBatch,CancellationToken,Task<IElevatedUpdateSession>> start)
  :this(batch,(approved,_,ct)=>start(approved,ct)){}
 private readonly SemaphoreSlim serial=new(1,1);private IElevatedUpdateSession? channel;private bool closed,refused;
 public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
 {
  if(!await serial.WaitAsync(0,CancellationToken.None))throw new InvalidOperationException("An elevated update is already in progress.");
  try
  {
   if(closed)throw new InvalidOperationException("This confirmed batch has ended.");
   if(ct.IsCancellationRequested||refused)return NoStart();
   batch.Claim(review.Fingerprint);
   try{channel??=await launch(batch,progress,ct);}
   catch(ElevationLaunchRefusedException){refused=true;return NoStart();}
   catch(OperationCanceledException)when(ct.IsCancellationRequested){return NoStart();}
   catch(Exception error){refused=true;return new(false,error is ElevationLaunchFailureException?error.Message:"Administrator approval could not be completed. No installer started.","NotStarted",error.HResult){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true};}
   // The transport never abandons an accepted native operation on token cancellation.
   return await channel.ApplyAsync(review.Fingerprint,progress,ct);
  }
  finally{if(ct.IsCancellationRequested)refused=true;serial.Release();}
 }
 private static AppUpdateResult NoStart()=>new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true};
 public async ValueTask DisposeAsync()
 {await serial.WaitAsync(CancellationToken.None);try{if(closed)return;closed=true;if(channel is not null)await channel.DisposeAsync();}finally{serial.Release();}}
}
