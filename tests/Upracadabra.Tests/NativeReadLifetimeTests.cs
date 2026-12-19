using Upracadabra.Core.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeReadLifetimeTests
{
 [Fact] public async Task Primitive_tail_survives_wrapper_timeout_and_roots_clear_only_after_drain()
 {
  var gate=new NativeReadLifetime();var done=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);var cleared=false;
  gate.RegisterRoots(()=>cleared=true);
  var actual=gate.TrackAsync(()=>done.Task,new object());
  await Assert.ThrowsAsync<TimeoutException>(()=>actual.WaitAsync(TimeSpan.FromMilliseconds(10)));
  Assert.False(await gate.QuiesceAsync(TimeSpan.FromMilliseconds(10),default));Assert.False(cleared);
  Assert.Throws<InvalidOperationException>(()=>gate.Enter());
  done.SetResult(1);await actual;
  Assert.True(await gate.QuiesceAsync(TimeSpan.FromSeconds(1),default));Assert.True(cleared);
  gate.Resume();using var next=gate.Enter();
 }
 [Fact] public async Task Production_recovery_primitive_wrapper_timeout_keeps_actual_work_counted()
 {var gate=new NativeReadLifetime();var completion=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);var cleared=false;gate.RegisterRoots(()=>cleared=true);await Assert.ThrowsAsync<TimeoutException>(()=>Upracadabra.Platform.Windows.AppUpdates.NativeDownloadCancellationEnvironment.AwaitPrimitiveAsync(gate,()=>completion.Task,TimeSpan.Zero,default,new object()));Assert.False(await gate.QuiesceAsync(TimeSpan.Zero,default));Assert.False(cleared);completion.SetResult(1);Assert.True(await gate.QuiesceAsync(TimeSpan.FromSeconds(1),default));Assert.True(cleared);}
 [Fact] public async Task Nested_reads_drain_and_new_admission_is_refused()
 {
  var gate=new NativeReadLifetime();var first=gate.Enter();var nested=gate.Enter();
  Assert.False(await gate.QuiesceAsync(TimeSpan.FromMilliseconds(10),default));first.Dispose();
  Assert.False(await gate.QuiesceAsync(TimeSpan.FromMilliseconds(10),default));nested.Dispose();
  Assert.True(await gate.QuiesceAsync(TimeSpan.FromSeconds(1),default));
 }
}
