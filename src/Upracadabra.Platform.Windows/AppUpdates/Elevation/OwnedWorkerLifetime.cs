namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
// Retain actual process-exit evidence even when a session wrapper times out or is disposed.
public sealed class OwnedWorkerLifetime
{
 public static OwnedWorkerLifetime Shared {get;}=new();
 private readonly object sync=new();private readonly HashSet<Task> exits=[];
 public void Track(Task exit){lock(sync)exits.Add(exit);_ = exit.ContinueWith(done=>{if(done.IsCompletedSuccessfully){lock(sync)exits.Remove(done);}else _=done.Exception;},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);}
 public Task DrainAsync(TimeSpan timeout,CancellationToken ct=default)
 {Task[] pending;lock(sync)pending=exits.ToArray();return Task.WhenAll(pending).WaitAsync(timeout,ct);}
}
internal sealed class WorkerExitUnconfirmedException(Exception error):Exception("The owned update helper has not confirmed its exit.",error);
