using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
namespace Upracadabra.App;
// An ordinary-token support diagnostic. Its only executor is synthetic; it never creates WinGet objects.
internal static class BatchElevationDiagnostic
{
 internal static async Task<int> RunAsync(string directory)
 {
  if(WindowsProcessIdentity.IsElevated())return 2;
  directory=Path.GetFullPath(directory);if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())return 2;Directory.CreateDirectory(directory);
  var checks=new List<string>();var passed=false;string? failure=null;
  void Check(bool value,string label){checks.Add((value?"PASS: ":"FAIL: ")+label);if(!value)throw new InvalidOperationException(label);}
  try
  {
   var a=Row("Fixture.A");var b=Row("Fixture.B");var backend=new FixtureBackend();var batch=new BatchUpdateCoordinator(backend);var prepared=await batch.PrepareAsync([a,b],default);
   Check(backend.Launches==0,"Preparation requests no elevation or executor");
   var result=await batch.ConfirmAsync(prepared,prepared.CreateConfirmation(),new Sink<BatchUpdateProgress>(),default);
   Check(result.UpdatedCount==2,"Both fixed synthetic targets return verified fixture outcomes");Check(backend.Launches==1&&backend.Executions==2,"Two needed updates share one lazy worker connection");Check(backend.Closed==1,"The worker exits and the pipe closes after the batch");
   var single=new AppUpdateCoordinator(backend);var review=await single.PrepareAsync(Row("Fixture.C"),null,default);var one=await single.ConfirmAsync(review,review.Fingerprint,new Sink<AppUpdateProgress>(),default);
   Check(one.VerifiedUpdated&&backend.Launches==2&&backend.Closed==2,"A later batch of one opens and closes fresh authority");
   var refused=new FixtureBackend{Refuse=true};var refusalQueue=new BatchUpdateCoordinator(refused);var refusal=await refusalQueue.PrepareAsync([a,b],default);var declined=await refusalQueue.ConfirmAsync(refusal,refusal.CreateConfirmation(),new Sink<BatchUpdateProgress>(),default);
   Check(refused.Launches==1&&refused.Executions==0,"Declining approval starts no synthetic native operation");Check(declined.CancellationRequested&&declined.Items.All(x=>x.NativeResult?.CompletionEvidence==UpdateCompletionEvidence.NoMutation),"Declining batch approval stops the remaining queue without uncertainty");
   var held=new FixtureBackend{Hold=true};var queue=new BatchUpdateCoordinator(held);var ready=await queue.PrepareAsync([a,b],default);using var cancel=new CancellationTokenSource();var running=queue.ConfirmAsync(ready,ready.CreateConfirmation(),new Sink<BatchUpdateProgress>(),cancel.Token);
   await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));cancel.Cancel();await held.CancellationSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));Check(!running.IsCompleted,"Cancellation retains monitoring of a noncancellable active operation");held.Finished.TrySetResult();var stopped=await running;
   Check(held.Executions==1&&stopped.Items[1].Disposition==BatchItemDisposition.Cancelled,"Stopping a batch never starts the remaining approved item");Check(held.Closed==1,"Canceled batch drains its active operation and closes its worker");
   using var canceled=new CancellationTokenSource();canceled.Cancel();var unused=new FixtureBackend();var controller=new AppUpdateCoordinator(unused);try{await controller.PrepareAsync(a,null,canceled.Token);}catch(OperationCanceledException){}Check(unused.Launches==0&&unused.Executions==0,"Cancellation before preparation never opens a worker");
   var authority=new ConfirmedUpdateBatch([review]);authority.Claim(review.Fingerprint);var rejected=false;try{authority.Claim(review.Fingerprint);}catch(InvalidOperationException){rejected=true;}Check(rejected,"A consumed confirmed identity cannot replay");
   var parent=new ElevationPeerFacts(11,100,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",false,true);var other=new ElevationPeerFacts(22,200,"S-1-5-21-2",2,parent.ImagePath,true,true);rejected=false;try{ElevationPeerPolicy.RequireParent(parent,11,100,other);}catch(ElevationIdentityException){rejected=true;}Check(rejected,"Different-account elevation is rejected before per-user mutation");
   passed=true;
  }
  catch(Exception error){failure=error.GetType().Name+": "+error.Message;}
  await File.WriteAllTextAsync(Path.Combine(directory,"batch-elevation.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,Failure=failure,UacRequests=0,RealNativeUpdates=0,RealInventoryCalls=0,OwnerDataAccessed=false,SeparateElevatedProcessTested=false,Execution="Synthetic executors through real core coordinators and local pipe worker/client; production UAC is not invoked."},new JsonSerializerOptions{WriteIndented=true}));return passed?0:1;
 }
 private static AppRow Row(string id)
 {
  var app=new InstalledApp(id,"Synthetic "+id,"Fixture publisher","1.0","x64","user","",["Inert batch diagnostic"]){ProductCode=id,InstallerType="exe",IdentityEvidence=[new("registry",id,"Synthetic "+id,"Fixture publisher","1.0","user","64")]};
  var release=new ReleaseMetadata(ManifestResolver.PublicSourceId,id,"2.0","","x64","exe",null){Scope="user",IsApplicable=true};
  // This execution fixture models a fresh affirmative installed-aware scan, bound to its inert installation.
  return OwnerOutcomeFixtures.NativeAvailable(new(app,new(MatchConfidence.High,CheckOutcome.Success,release,VersionRelation.Greater,DateTimeOffset.UtcNow,"Synthetic; not this PC's inventory"),AppStatus.UpdateAvailable,false));
 }
 private sealed class Sink<T>:IProgress<T>{public void Report(T value){}}
 private sealed class FixtureBackend:IAppUpdateBackend,IConfirmedUpdateBatchBackend
 {
  internal int Launches,Executions,Closed;internal bool Refuse,Hold;
  internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),CancellationSeen=new(TaskCreationOptions.RunContinuationsAsynchronously),Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
  private ElevationBatchSession? current;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(new AppUpdateReview(row,"Fixture publisher",[],[],false,DateTimeOffset.UtcNow){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1,RequiresAdministratorApproval=true});}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>NativeUpdateHandoff.ApplyAsync(review,progress,ct,()=>throw new InvalidOperationException("Inert required update used the wrong route."),current);
  public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews){if(current is not null)throw new InvalidOperationException("Overlapping synthetic scope");current=new(new(reviews),LaunchAsync);return new Lease(this,current);}
  private async Task<IElevatedUpdateSession> LaunchAsync(ConfirmedUpdateBatch batch,CancellationToken ct)
  {
   Launches++;if(Refuse)throw new ElevationLaunchRefusedException();var id=Guid.NewGuid();using var user=WindowsIdentity.GetCurrent();var server=ElevationLocalPipe.Create(id,user.User!.Value);var client=new NamedPipeClientStream(".",ElevationLocalPipe.Name(id),PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
   await Task.WhenAll(server.WaitForConnectionAsync(ct),client.ConnectAsync(ct));
   if(ElevationLocalPipe.ClientPid(server)!=Environment.ProcessId||ElevationLocalPipe.ServerPid(client)!=Environment.ProcessId)throw new InvalidOperationException("Wrong inert kernel peer.");
   var worker=new ElevationWorkerSession(async(_,progress,token)=>{Executions++;progress.Report(new(AppUpdatePhase.Installing));using var watch=token.Register(()=>CancellationSeen.TrySetResult());Entered.TrySetResult();if(Hold)await Finished.Task;return new(true,"Synthetic version verification complete","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};},ElevationBatchSeal.Digest(batch)).RunAsync(client,CancellationToken.None);
   var session=await ElevationPipeSession.ConnectAsync(server,batch,ct);return new Connection(this,session,server,client,worker);
  }
  private sealed class Lease(FixtureBackend owner,ElevationBatchSession session):IAsyncDisposable{public async ValueTask DisposeAsync(){try{await session.DisposeAsync();}finally{owner.current=null;}}}
  private sealed class Connection(FixtureBackend owner,IElevatedUpdateSession session,Stream server,Stream client,Task worker):IElevatedUpdateSession
  {
   public Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>session.ApplyAsync(fingerprint,progress,ct);
   public async ValueTask DisposeAsync(){try{await session.DisposeAsync();await worker.WaitAsync(TimeSpan.FromSeconds(3));owner.Closed++;}finally{await server.DisposeAsync();await client.DisposeAsync();}}
  }
 }
}
