using System.Diagnostics;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
// Retain the original process handle: PID reuse and duplicated pipe handles cannot hide its exit.
public sealed class WindowsParentLifetime:IAsyncDisposable
{
 private readonly Process parent;private readonly CancellationTokenSource stop=new(),watchStop=new();private readonly Task watcher;
 public CancellationToken Token=>stop.Token;
 private WindowsParentLifetime(Process value){parent=value;watcher=WatchAsync();}
 public static WindowsParentLifetime Open(int pid,long createdUtcTicks)
 {
  Process process;try{process=Process.GetProcessById(pid);}catch(ArgumentException error){throw new InvalidOperationException("The original update window has ended.",error);}
  try{_=process.SafeHandle;if(process.StartTime.ToUniversalTime().Ticks!=createdUtcTicks)throw new InvalidOperationException("The original update window has ended.");return new(process);}
  catch{process.Dispose();throw;}
 }
 private async Task WatchAsync(){try{await parent.WaitForExitAsync(watchStop.Token);stop.Cancel();}catch(OperationCanceledException)when(watchStop.IsCancellationRequested){}}
 public async ValueTask DisposeAsync(){watchStop.Cancel();try{await watcher;}finally{parent.Dispose();watchStop.Dispose();stop.Dispose();}}
}
