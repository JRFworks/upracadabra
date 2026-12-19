using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ElevationBoundaryLifetimeTests
{
 private sealed class Pair(NamedPipeServerStream parent,NamedPipeClientStream worker):IAsyncDisposable
 {
  public Stream Parent=>parent;public Stream Worker=>worker;
  public static async Task<Pair> Create(){var name="Upracadabra.Boundary."+Guid.NewGuid().ToString("N");var a=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);var b=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);await Task.WhenAll(a.WaitForConnectionAsync(),b.ConnectAsync());return new(a,b);}
  public async ValueTask DisposeAsync(){await parent.DisposeAsync();await worker.DisposeAsync();}
 }
 private sealed class Clock:TimeProvider
 {
  private readonly ManualClock inner=new();
  public TaskCompletionSource Initial=new(TaskCreationOptions.RunContinuationsAsynchronously),Idle=new(TaskCreationOptions.RunContinuationsAsynchronously),Activity=new(TaskCreationOptions.RunContinuationsAsynchronously),ReadyWritten=new(TaskCreationOptions.RunContinuationsAsynchronously);private int idleChanges;
  public override DateTimeOffset GetUtcNow()=>inner.GetUtcNow();
  public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan due,TimeSpan period){var timer=new Timer(this,inner.CreateTimer(callback,state,due,period),due==TimeSpan.FromSeconds(5));timer.Observe(due);return timer;}
  private sealed class Timer(Clock clock,ITimer inner,bool isWrite):ITimer
  {public void Observe(TimeSpan due){if(due==TimeSpan.FromSeconds(10))clock.Initial.TrySetResult();if(due==TimeSpan.FromMinutes(2)){clock.Idle.TrySetResult();if(Interlocked.Increment(ref clock.idleChanges)>1)clock.Activity.TrySetResult();}}public bool Change(TimeSpan due,TimeSpan period){var changed=inner.Change(due,period);Observe(due);return changed;}public void Dispose(){inner.Dispose();if(isWrite)clock.ReadyWritten.TrySetResult();}public async ValueTask DisposeAsync(){await inner.DisposeAsync();if(isWrite)clock.ReadyWritten.TrySetResult();}}
  public void Advance(TimeSpan value)=>inner.Advance(value);
 }
 private static ElevationBatchEnvelope Envelope(AppUpdateReview review)=>new(Guid.NewGuid(),DateTimeOffset.UtcNow,[review]);
 private static string Digest(ElevationBatchEnvelope envelope)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(envelope)));
 private static AppUpdateResult Done()=>new(true,"Synthetic completion","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
 [Theory(Timeout=10000)][InlineData(false)][InlineData(true)]public async Task LaunchCommitmentRejectsSubstitutedBatchOrUnboundMetadata(bool metadataOnly)
 {
  await using var pair=await Pair.Create();var review=BatchElevationTests.Review();var expected=Envelope(review);var changed=metadataOnly?expected with{ConfirmedAt=expected.ConfirmedAt.AddSeconds(-1)}:expected with{Reviews=[BatchElevationTests.Review("Fixture.Other")]};var calls=0;
  var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Done());},Digest(expected)).RunAsync(pair.Worker,default);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=changed});var reply=await wire.ReadAsync(default).WaitAsync(TimeSpan.FromSeconds(2));Assert.NotEqual("ready",reply?.Kind);await worker.WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(0,calls);}
  finally{await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Fact(Timeout=10000)]public async Task InitialEnvelopeHasBoundedWaitWithoutNativeExecution()
 {
  await using var pair=await Pair.Create();var clock=new Clock();var calls=0;var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Done());},Digest(Envelope(BatchElevationTests.Review())),clock).RunAsync(pair.Worker,default);
  try{await clock.Initial.Task.WaitAsync(TimeSpan.FromSeconds(1));clock.Advance(TimeSpan.FromSeconds(10));await worker.WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(0,calls);}
  finally{await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Fact(Timeout=10000)]public async Task InactivePipeCannotRetainTheWorkerIndefinitely()
 {
  await using var pair=await Pair.Create();var clock=new Clock();var e=Envelope(BatchElevationTests.Review());var calls=0;var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Done());},Digest(e),clock).RunAsync(pair.Worker,default);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=e});Assert.Equal("ready",(await wire.ReadAsync(default))!.Kind);await clock.Idle.Task.WaitAsync(TimeSpan.FromSeconds(1));await clock.ReadyWritten.Task.WaitAsync(TimeSpan.FromSeconds(2));clock.Advance(TimeSpan.FromMinutes(2));await worker.WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(0,calls);}
  finally{await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 private sealed class HeldWrite(Stream inner):Stream
 {
  public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Disposed=new(TaskCreationOptions.RunContinuationsAsynchronously);public bool Hold;
  public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
  public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default){if(Hold){Entered.TrySetResult();await Disposed.Task;throw new ObjectDisposedException(nameof(HeldWrite));}await inner.WriteAsync(buffer,ct);}
  public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)=>inner.ReadAsync(buffer,ct);
  public override Task FlushAsync(CancellationToken ct)=>inner.FlushAsync(ct);public override void Flush()=>inner.Flush();public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long v)=>throw new NotSupportedException();
  protected override void Dispose(bool disposing){if(disposing){Disposed.TrySetResult();inner.Dispose();}base.Dispose(disposing);}public override async ValueTask DisposeAsync(){Disposed.TrySetResult();await inner.DisposeAsync();GC.SuppressFinalize(this);}
 }
 [Theory(Timeout=10000)][InlineData(false)][InlineData(true)]public async Task IndependentParentLossUnblocksTransportButStillDrainsNativeWork(bool cancellationNeedsTransportRelease)
 {
  await using var pair=await Pair.Create();await using var held=new HeldWrite(pair.Worker);using var gone=new CancellationTokenSource();var e=Envelope(BatchElevationTests.Review());var nativeStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var terminal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
  var worker=new ElevationWorkerSession(async(_,progress,token)=>{using var callback=token.Register(()=>{if(cancellationNeedsTransportRelease)held.Disposed.Task.GetAwaiter().GetResult();});calls++;held.Hold=true;nativeStarted.TrySetResult();progress.Report(new(AppUpdatePhase.Installing));await terminal.Task;return Done();},Digest(e)).RunAsync(held,gone.Token);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=e});Assert.Equal("ready",(await wire.ReadAsync(default))!.Kind);await wire.SendAsync(new("apply"){Fingerprint=e.Reviews[0].Fingerprint});Assert.Equal("accepted",(await wire.ReadAsync(default))!.Kind);await nativeStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));var canceled=Task.Run(()=>gone.Cancel());await held.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(2));Assert.False(worker.IsCompleted);await canceled.WaitAsync(TimeSpan.FromSeconds(2));terminal.TrySetResult();await worker.WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(1,calls);}
  finally{terminal.TrySetResult();await held.DisposeAsync();await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Fact(Timeout=10000)]public async Task LiveBatchActivityKeepsLongMixedQueuesFromIdleExpiry()
 {
  await using var pair=await Pair.Create();var clock=new Clock();var e=Envelope(BatchElevationTests.Review());var worker=new ElevationWorkerSession((_,_,_)=>Task.FromResult(Done()),Digest(e),clock).RunAsync(pair.Worker,default);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=e});Assert.Equal("ready",(await wire.ReadAsync(default))!.Kind);await clock.Idle.Task.WaitAsync(TimeSpan.FromSeconds(2));await clock.ReadyWritten.Task.WaitAsync(TimeSpan.FromSeconds(2));clock.Advance(TimeSpan.FromMinutes(1));await wire.SendAsync(new("ping"));await clock.Activity.Task.WaitAsync(TimeSpan.FromSeconds(2));clock.Advance(TimeSpan.FromMinutes(1)+TimeSpan.FromSeconds(1));Assert.False(worker.IsCompleted);await wire.SendAsync(new("close"));Assert.Equal("closed",(await wire.ReadAsync(default))!.Kind);await worker.WaitAsync(TimeSpan.FromSeconds(2));}
  finally{await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Fact(Timeout=10000)]public async Task ALongActiveNativeInstallIsNeverCutOffByIdleTimeout()
 {
  await using var pair=await Pair.Create();var clock=new Clock();var e=Envelope(BatchElevationTests.Review());var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var terminal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var worker=new ElevationWorkerSession(async(_,_,_)=>{entered.TrySetResult();await terminal.Task;return Done();},Digest(e),clock).RunAsync(pair.Worker,default);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=e});Assert.Equal("ready",(await wire.ReadAsync(default))!.Kind);await wire.SendAsync(new("apply"){Fingerprint=e.Reviews[0].Fingerprint});Assert.Equal("accepted",(await wire.ReadAsync(default))!.Kind);await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));clock.Advance(TimeSpan.FromHours(1));Assert.False(worker.IsCompleted);terminal.TrySetResult();Assert.Equal("result",(await wire.ReadAsync(default))!.Kind);await wire.SendAsync(new("close"));Assert.Equal("closed",(await wire.ReadAsync(default))!.Kind);await worker.WaitAsync(TimeSpan.FromSeconds(2));}
  finally{terminal.TrySetResult();await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Fact]public async Task OriginalProcessWatchPinsCreationIdentityAndDisposesWithoutStoppingIt()
 {using var process=System.Diagnostics.Process.GetCurrentProcess();await using(var lifetime=WindowsParentLifetime.Open(process.Id,process.StartTime.ToUniversalTime().Ticks)){Assert.False(lifetime.Token.IsCancellationRequested);}Assert.False(process.HasExited);Assert.Throws<InvalidOperationException>(()=>WindowsParentLifetime.Open(process.Id,process.StartTime.ToUniversalTime().Ticks+1));}

 [Theory(Timeout=10000)][InlineData(false)][InlineData(true)]public async Task BlockedAcknowledgementOrTerminalReplyCannotOutliveInactiveDeadline(bool terminalReply)
 {
  await using var pair=await Pair.Create();await using var held=new HeldWrite(pair.Worker);var clock=new Clock();var e=Envelope(BatchElevationTests.Review());var calls=0;
  var worker=new ElevationWorkerSession((_,_,_)=>{calls++;held.Hold=true;return Task.FromResult(Done());},Digest(e),clock).RunAsync(held,default);
  try{var wire=new ElevationWire(pair.Parent);await wire.SendAsync(new("begin"){Batch=e});Assert.Equal("ready",(await wire.ReadAsync(default))!.Kind);if(!terminalReply)held.Hold=true;await wire.SendAsync(new("apply"){Fingerprint=e.Reviews[0].Fingerprint});if(terminalReply)Assert.Equal("accepted",(await wire.ReadAsync(default))!.Kind);await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));clock.Advance(TimeSpan.FromMinutes(2));await worker.WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(terminalReply?1:0,calls);}
  finally{await held.DisposeAsync();await pair.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(2));}
 }
 [Theory(Timeout=10000)][InlineData(null)][InlineData("")][InlineData("bad")]public async Task MissingOrMalformedLaunchCommitmentNeverReadsOrExecutes(string? digest)
 {await using var pair=await Pair.Create();var calls=0;await new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Done());},digest!).RunAsync(pair.Worker,default).WaitAsync(TimeSpan.FromSeconds(2));Assert.Equal(0,calls);}

}
