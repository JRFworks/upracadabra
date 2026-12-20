using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class BatchElevationTests
{
 internal static AppUpdateReview Review(string id="Fixture.A")
 {
  var row=new AppRow(new(id,id,"Publisher","1.0","x64","user","",["Fixture"]){ProductCode=id,InstallerType="msi"},new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,id,"2.0","","x64","msi",null){Scope="user",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"Fixture"),AppStatus.UpdateAvailable,false);
  row=NativeScanFixture.Available(row); // This execution fixture includes affirmative scan evidence.
  return new(row,"Publisher",[],[],false,DateTimeOffset.UtcNow){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1};
 }
 private sealed class Channel:IElevatedUpdateSession
 {
  public int Calls,Closed;public TaskCompletionSource<AppUpdateResult>? Pending;public List<string> Targets=[];
  public Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct){Calls++;Targets.Add(fingerprint);return Pending?.Task??Task.FromResult(new AppUpdateResult(true,"Verified","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted});}
  public ValueTask DisposeAsync(){Closed++;return ValueTask.CompletedTask;}
 }
 private sealed class Sink:IProgress<AppUpdateProgress>
 {
  public List<AppUpdatePhase> Phases {get;}=[];
  public void Report(AppUpdateProgress value) => Phases.Add(value.Phase);
 }
 [Fact]
 public async Task OnlyTheInitialWindowsRequestReceivesTheApprovalProgressChannel()
 {
  var first=Review();
  var next=Review("Fixture.B");
  var sink=new Sink();
  var channel=new Channel();
  await using var session=new ElevationBatchSession(new([first,next]),(_,progress,ct)=>
  {
   progress.Report(new(AppUpdatePhase.ApprovalRequested));
   return Task.FromResult<IElevatedUpdateSession>(channel);
  });
  await session.ApplyAsync(first,sink,default);
  await session.ApplyAsync(next,sink,default);
  Assert.Equal(AppUpdatePhase.ApprovalRequested,Assert.Single(sink.Phases));
  Assert.Equal(2,channel.Calls);
 }
 [Fact]public void ChangedOrAddedItemCannotBorrowApprovedAuthority()
 {var a=Review();var batch=new ConfirmedUpdateBatch([a]);Assert.Throws<InvalidOperationException>(()=>batch.Claim((a with{Publisher="Other"}).Fingerprint));Assert.Throws<InvalidOperationException>(()=>batch.Claim(Review("Fixture.B").Fingerprint));Assert.Equal(a.Fingerprint,batch.Claim(a.Fingerprint).Fingerprint);}
 [Fact]public void ApprovedItemIsSingleUse()
 {var a=Review();var batch=new ConfirmedUpdateBatch([a]);batch.Claim(a.Fingerprint);Assert.Throws<InvalidOperationException>(()=>batch.Claim(a.Fingerprint));}
 [Fact]public void StaleOrDuplicateReviewsCannotCreateAuthority()
 {var a=Review();Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([a,a]));Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([a with{CreatedAt=DateTimeOffset.UtcNow.AddMinutes(-6)}]));}
 [Theory][InlineData("scope")][InlineData("architecture")][InlineData("registration")]
 public void DistinctInstalledCopiesOfOneProductKeepSeparateAuthority(string difference)
 {
  var a=Review();var installed=a.Row.Installed;
  var second=difference switch
  {
   "scope"=>installed with{Scope="machine"},
   "architecture"=>installed with{Architecture="x86"},
   _=>installed with{IdentityEvidence=[new("registry","second-copy",installed.Name,installed.Publisher,"1.0","user","64")]}
  };
  var b=a with{Row=a.Row with{Installed=second}};
  Assert.Equal(a.Row.Installed.Identity,b.Row.Installed.Identity);
  Assert.NotEqual(Upracadabra.Core.Inventory.InstalledInstanceKey.For(installed),Upracadabra.Core.Inventory.InstalledInstanceKey.For(second));
  var batch=new ConfirmedUpdateBatch([a,b]);
  Assert.Equal(a.Fingerprint,batch.Claim(a.Fingerprint).Fingerprint);Assert.Equal(b.Fingerprint,batch.Claim(b.Fingerprint).Fingerprint);
  Assert.Throws<InvalidOperationException>(()=>batch.Claim(a.Fingerprint));Assert.Throws<InvalidOperationException>(()=>batch.Claim(b.Fingerprint));
 }
 [Fact]public void MutatingInputCollectionsCannotExpandAuthority()
 {var terms=new List<UpdateAgreement>{new("Terms","Approved","https://example.test")};var a=Review()with{PackageAgreements=terms};var approved=a.Fingerprint;var b=new ConfirmedUpdateBatch([a]);terms[0]=new("Terms","Changed","https://example.test");Assert.Equal("Approved",b.Claim(approved).PackageAgreements[0].Text);Assert.Throws<InvalidOperationException>(()=>b.Claim(a.Fingerprint));}
 [Fact]public async Task TwoNeededItemsShareOneLazyLaunch()
 {var a=Review();var b=Review("Fixture.B");var starts=0;var channel=new Channel();await using(var batch=new ElevationBatchSession(new([a,b]),(_,_)=>{starts++;return Task.FromResult<IElevatedUpdateSession>(channel);})){Assert.Equal(0,starts);Assert.True((await batch.ApplyAsync(a,new Sink(),default)).VerifiedUpdated);Assert.True((await batch.ApplyAsync(b,new Sink(),default)).VerifiedUpdated);Assert.Equal(1,starts);}Assert.Equal(1,channel.Closed);Assert.Equal(new[]{a.Fingerprint,b.Fingerprint},channel.Targets);}
 [Fact]public async Task BatchWithoutElevatedItemsNeverLaunches()
 {var starts=0;await using(var b=new ElevationBatchSession(new([Review()]),(_,_)=>{starts++;throw new Exception();})){}Assert.Equal(0,starts);}
 [Fact]public async Task NewBatchHasNewAuthorityAndLaunch()
 {var starts=0;var a=Review();foreach(var ignored in new[]{1,2}){await using var b=new ElevationBatchSession(new([a]),(_,_)=>{starts++;return Task.FromResult<IElevatedUpdateSession>(new Channel());});await b.ApplyAsync(a,new Sink(),default);}Assert.Equal(2,starts);}
 [Fact]public async Task CancellationBeforeLaunchIsTrustedNoMutation()
 {var starts=0;var a=Review();await using var b=new ElevationBatchSession(new([a]),(_,_)=>{starts++;throw new Exception();});using var c=new CancellationTokenSource();c.Cancel();var r=await b.ApplyAsync(a,new Sink(),c.Token);Assert.Equal(UpdateCompletionEvidence.NoMutation,r.CompletionEvidence);Assert.False(r.ReconciliationRequired);Assert.Equal(0,starts);}
 [Fact]public async Task UacRefusalDoesNotLeaveAHelperOrUncertainAttempt()
 {var a=Review();var starts=0;await using var b=new ElevationBatchSession(new([a]),(_,_)=>{starts++;throw new ElevationLaunchRefusedException();});var r=await b.ApplyAsync(a,new Sink(),default);Assert.Equal("Cancelled",r.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,r.CompletionEvidence);Assert.False(r.ReconciliationRequired);Assert.Equal(1,starts);Assert.True(r.BatchStopRequested);}
 [Fact]public async Task CancellationDoesNotAbandonNoncancellableNativeCompletion()
 {var a=Review();var channel=new Channel{Pending=new(TaskCreationOptions.RunContinuationsAsynchronously)};await using var b=new ElevationBatchSession(new([a]),(_,_)=>Task.FromResult<IElevatedUpdateSession>(channel));using var c=new CancellationTokenSource();var task=b.ApplyAsync(a,new Sink(),c.Token);c.Cancel();Assert.False(task.IsCompleted);channel.Pending.SetResult(new(true,"Verified","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted});Assert.True((await task).VerifiedUpdated);}
 [Fact]public async Task CancellationStopsRemainingApprovedItemsEvenWithANewToken()
 {var a=Review();var second=Review("Fixture.B");var channel=new Channel{Pending=new(TaskCreationOptions.RunContinuationsAsynchronously)};await using var b=new ElevationBatchSession(new([a,second]),(_,_)=>Task.FromResult<IElevatedUpdateSession>(channel));using var c=new CancellationTokenSource();var task=b.ApplyAsync(a,new Sink(),c.Token);c.Cancel();channel.Pending.SetResult(new(true,"Verified","Ok"));await task;var next=await b.ApplyAsync(second,new Sink(),default);Assert.Equal("Cancelled",next.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,next.CompletionEvidence);Assert.Equal(1,channel.Calls);}
 [Fact]public void WorkerRestoresOriginalBatchTimeWithoutPretendingQueuedReviewsAreNew()
 {var confirmed=DateTimeOffset.UtcNow.AddMinutes(-20);var a=Review()with{CreatedAt=confirmed};var batch=new ConfirmedUpdateBatch([a],confirmed,Guid.NewGuid());Assert.Equal(a.Fingerprint,batch.Claim(a.Fingerprint).Fingerprint);Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([a],DateTimeOffset.UtcNow,Guid.NewGuid()));}
 [Fact]public async Task LaunchFailureBeforeAnyApplyIsKnownNoMutation()
 {var a=Review();await using var b=new ElevationBatchSession(new([a]),(_,_)=>throw new IOException("Isolated helper unavailable"));var result=await b.ApplyAsync(a,new Sink(),default);Assert.False(result.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);}
 [Fact]public async Task ClosedBatchCannotLaunchAgain()
 {var a=Review();var starts=0;var b=new ElevationBatchSession(new([a]),(_,_)=>{starts++;throw new Exception();});await b.DisposeAsync();await Assert.ThrowsAsync<InvalidOperationException>(()=>b.ApplyAsync(a,new Sink(),default));Assert.Equal(0,starts);}
}
