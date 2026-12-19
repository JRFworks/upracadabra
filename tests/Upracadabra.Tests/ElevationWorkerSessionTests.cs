using System.IO.Pipes;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ElevationWorkerSessionTests
{
 private sealed class Sink:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress value){}}
 private sealed class Pair(NamedPipeServerStream parent,NamedPipeClientStream worker):IAsyncDisposable
 {
  public Stream Parent=>parent;public Stream Worker=>worker;
  public static async Task<Pair> Create(){var name="Upracadabra.Inert."+Guid.NewGuid().ToString("N");var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);await Task.WhenAll(server.WaitForConnectionAsync(),client.ConnectAsync()).WaitAsync(TimeSpan.FromSeconds(3));return new(server,client);}
  public async ValueTask DisposeAsync(){await parent.DisposeAsync();await worker.DisposeAsync();}
 }
 private static AppUpdateResult Updated()=>new(true,"Verified","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
 [Fact(Timeout=10000)]public async Task WorkerExecutesOnlyUnusedApprovedFingerprints()
 {
  await using var pair=await Pair.Create();var a=BatchElevationTests.Review();var b=BatchElevationTests.Review("Fixture.B");var seen=new List<string>();var authority=new ConfirmedUpdateBatch([a,b]);
  var worker=new ElevationWorkerSession((r,_,_)=>{seen.Add(r.Row.Installed.Identity);return Task.FromResult(Updated());},ElevationBatchSeal.Digest(authority)).RunAsync(pair.Worker,default);
  await using(var channel=await ElevationPipeSession.ConnectAsync(pair.Parent,authority,default))
  {Assert.True((await channel.ApplyAsync(a.Fingerprint,new Sink(),default)).VerifiedUpdated);Assert.True((await channel.ApplyAsync(b.Fingerprint,new Sink(),default)).VerifiedUpdated);var replay=await channel.ApplyAsync(a.Fingerprint,new Sink(),default);Assert.False(replay.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NoMutation,replay.CompletionEvidence);}
  await worker.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(new[]{"Fixture.A","Fixture.B"},seen);
 }
 [Fact(Timeout=10000)]public async Task AddedIdentityNeverReachesNativeBoundary()
 {
  await using var pair=await Pair.Create();var calls=0;var authority=new ConfirmedUpdateBatch([BatchElevationTests.Review()]);var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Updated());},ElevationBatchSeal.Digest(authority)).RunAsync(pair.Worker,default);
  await using(var channel=await ElevationPipeSession.ConnectAsync(pair.Parent,authority,default)){var r=await channel.ApplyAsync(BatchElevationTests.Review("Fixture.C").Fingerprint,new Sink(),default);Assert.False(r.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NoMutation,r.CompletionEvidence);}
  await worker.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(0,calls);
 }
 [Fact(Timeout=10000)]public async Task CancelStopsQueueButDrainsNoncancellableInstallation()
 {
  await using var pair=await Pair.Create();var a=BatchElevationTests.Review();var b=BatchElevationTests.Review("Fixture.B");var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var cancellationSeen=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finished=new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;var authority=new ConfirmedUpdateBatch([a,b]);
  var worker=new ElevationWorkerSession((_,progress,ct)=>{calls++;progress.Report(new(AppUpdatePhase.Installing));ct.Register(()=>cancellationSeen.TrySetResult());entered.TrySetResult();return finished.Task;},ElevationBatchSeal.Digest(authority)).RunAsync(pair.Worker,default);
  await using(var channel=await ElevationPipeSession.ConnectAsync(pair.Parent,authority,default))
  {using var ct=new CancellationTokenSource();var apply=channel.ApplyAsync(a.Fingerprint,new Sink(),ct.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));ct.Cancel();await cancellationSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.False(apply.IsCompleted);Assert.False(worker.IsCompleted);finished.SetResult(Updated());Assert.True((await apply).VerifiedUpdated);var skipped=await channel.ApplyAsync(b.Fingerprint,new Sink(),default);Assert.Equal(UpdateCompletionEvidence.NoMutation,skipped.CompletionEvidence);Assert.Equal(1,calls);}
  await worker.WaitAsync(TimeSpan.FromSeconds(3));
 }
 [Fact(Timeout=10000)]public async Task ParentDisconnectStartsNoMoreWorkAndWaitsForTerminalNativeResult()
 {
  await using var pair=await Pair.Create();var review=BatchElevationTests.Review();var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var terminal=new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
  var envelope=new ElevationBatchEnvelope(Guid.NewGuid(),DateTimeOffset.UtcNow,[review]);
  var worker=new ElevationWorkerSession((_,_,ct)=>{ct.Register(()=>stopped.TrySetResult());started.TrySetResult();return terminal.Task;},ElevationBatchSeal.Digest(envelope)).RunAsync(pair.Worker,default);
  var parent=new ElevationWire(pair.Parent);await parent.SendAsync(new("begin"){Batch=envelope});Assert.Equal("ready",(await parent.ReadAsync(default))!.Kind);await parent.SendAsync(new("apply"){Fingerprint=review.Fingerprint});Assert.Equal("accepted",(await parent.ReadAsync(default))!.Kind);await started.Task.WaitAsync(TimeSpan.FromSeconds(3));await parent.DisposeAsync();await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.False(worker.IsCompleted);terminal.SetResult(Updated());await worker.WaitAsync(TimeSpan.FromSeconds(3));
 }
 [Fact(Timeout=10000)]public async Task HelperDisconnectAfterPossibleHandoffIsUncertain()
 {
  await using var pair=await Pair.Create();var r=BatchElevationTests.Review();var fake=Task.Run(async()=>{await using var w=new ElevationWire(pair.Worker);await w.ReadAsync(default);await w.SendAsync(new("ready"));await w.ReadAsync(default);await w.SendAsync(new("accepted"){Fingerprint=r.Fingerprint});});
  await using(var channel=await ElevationPipeSession.ConnectAsync(pair.Parent,new([r]),default)){var outcome=await channel.ApplyAsync(r.Fingerprint,new Sink(),default);Assert.False(outcome.VerifiedUpdated);Assert.True(outcome.ReconciliationRequired);Assert.Equal(UpdateCompletionEvidence.Unknown,outcome.CompletionEvidence);}await fake;
 }
 [Theory(Timeout=10000)][InlineData(true)][InlineData(false)]public async Task MissingBatchReviewDataIsRejectedWithoutCrashingOrExecuting(bool missingCollection)
 {
  await using var pair=await Pair.Create();var calls=0;var message=new ElevationMessage("begin"){Batch=new(Guid.NewGuid(),DateTimeOffset.UtcNow,missingCollection?null!:[null!])};var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Updated());},ElevationBatchSeal.Digest(message.Batch!)).RunAsync(pair.Worker,default);var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message);var header=new byte[4];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header,bytes.Length);await pair.Parent.WriteAsync(header);await pair.Parent.WriteAsync(bytes);await pair.Parent.FlushAsync();await worker.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(0,calls);
 }
 [Fact(Timeout=10000)]public async Task CancelBeforeSendingApplyNeverReachesTheWorkerExecutor()
 {
  await using var pair=await Pair.Create();var r=BatchElevationTests.Review();var calls=0;var authority=new ConfirmedUpdateBatch([r]);var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(Updated());},ElevationBatchSeal.Digest(authority)).RunAsync(pair.Worker,default);
  await using(var channel=await ElevationPipeSession.ConnectAsync(pair.Parent,authority,default)){using var ct=new CancellationTokenSource();ct.Cancel();var outcome=await channel.ApplyAsync(r.Fingerprint,new Sink(),ct.Token);Assert.Equal(UpdateCompletionEvidence.NoMutation,outcome.CompletionEvidence);}await worker.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(0,calls);
 }
}
