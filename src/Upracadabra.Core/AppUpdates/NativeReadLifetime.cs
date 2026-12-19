namespace Upracadabra.Core.AppUpdates;
// Admission covers real native work, including tails whose callers stopped waiting.
// Nested reads may safely fail once quiescing starts; they never evade admission.
public sealed class NativeReadLifetime
{
 public static NativeReadLifetime Shared { get; } = new();
 private readonly object sync=new();private readonly List<Action> roots=[];private int active;private bool paused;
 private TaskCompletionSource drained=Completed();
 private static TaskCompletionSource Completed(){var value=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);value.SetResult();return value;}
 public bool Paused {get{lock(sync)return paused;}}
 public IDisposable Enter()
 {
  lock(sync){if(paused)throw new InvalidOperationException("WinGet reads are paused while Windows activates App Installer.");if(active++==0)drained=new(TaskCreationOptions.RunContinuationsAsynchronously);return new Lease(this);}
 }
 private void Leave(){lock(sync){if(--active==0)drained.TrySetResult();}}
 private sealed class Lease(NativeReadLifetime owner):IDisposable
 {private NativeReadLifetime? current=owner;public void Dispose()=>Interlocked.Exchange(ref current,null)?.Leave();}
 public Task<T> TrackAsync<T>(Func<Task<T>> start,params object[] owners)
 {
  var task=TrackCoreAsync(start,owners);
  _=task.ContinueWith(done=>_=done.Exception,CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
  return task;
 }
 private async Task<T> TrackCoreAsync<T>(Func<Task<T>> start,object[] owners)
 {using var lease=Enter();try{return await start().ConfigureAwait(false);}finally{GC.KeepAlive(owners);}}
 public void RegisterRoots(Action clear){lock(sync){if(paused)throw new InvalidOperationException("Native reads are paused.");roots.Add(clear);}}
 public async Task<bool> QuiesceAsync(TimeSpan timeout,CancellationToken ct)
 {
  Task wait;lock(sync){paused=true;wait=drained.Task;}
  try{await wait.WaitAsync(timeout,ct).ConfigureAwait(false);}catch(TimeoutException){return false;}
  lock(sync){if(active!=0)return false;foreach(var clear in roots)clear();}return true;
 }
 public void Resume(){lock(sync){paused=false;}}
}
