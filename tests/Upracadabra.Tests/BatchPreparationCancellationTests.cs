using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class BatchPreparationCancellationTests
{
 [Theory]
 [InlineData("before",false)]
 [InlineData("held",false)][InlineData("held",true)]
 [InlineData("source-before",false)][InlineData("source-before",true)]
 [InlineData("source-held",false)][InlineData("source-held",true)]
 public async Task KnownPreparationCancellationDeclinesCleanlyWithoutErasingRealFailures(string phase,bool withFailure)
 {
  var backend=new Backend(phase,withFailure);var coordinator=new BatchUpdateCoordinator(backend);using var cancel=new CancellationTokenSource();
  var rows=new[]{Row("A"),Row("B"),Row("C")};BatchUpdatePreparation preparation;
  if(phase.StartsWith("source"))
  {
   var initial=await coordinator.PrepareAsync(rows,default);
   var consents=initial.Items.Where(x=>x.Review?.SourceConsentRequired==true).ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint);
   if(phase=="source-before")cancel.Cancel();
   var pending=coordinator.AcceptSourcesAsync(initial,consents,cancel.Token);
   if(phase=="source-held"){await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));cancel.Cancel();}
   preparation=await pending.WaitAsync(TimeSpan.FromSeconds(3));
  }
  else
  {
   if(phase=="before")cancel.Cancel();
   var pending=coordinator.PrepareAsync(rows,cancel.Token);
   if(phase=="held"){await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));cancel.Cancel();}
   preparation=await pending.WaitAsync(TimeSpan.FromSeconds(3));
  }
  Assert.True(preparation.Cancelled);Assert.Equal(0,preparation.ReadyCount);
  var result=preparation.Decline();Assert.Equal(3,result.Items.Count);Assert.Equal(0,result.AttemptedCount);Assert.True(result.CancellationRequested);
  Assert.Equal(rows.Select(x=>x.Installed.Identity),result.Items.Select(x=>x.Row.Installed.Identity));
  for(var index=0;index<result.Items.Count;index++)
  {
   var item=preparation.Items[index];var outcome=result.Items[index];Assert.Same(item.Row,outcome.Row);
   if(withFailure&&index==0){Assert.False(item.PreparationCancelled);Assert.Equal(BatchItemDisposition.Blocked,outcome.Disposition);Assert.Same(backend.Failure,outcome.PreparationFailure);Assert.Equal(backend.Failure.Message,outcome.Message);Assert.Null(outcome.NativeResult);}
   else
   {
    Assert.True(item.PreparationCancelled);Assert.Equal(BatchItemDisposition.Cancelled,outcome.Disposition);Assert.Null(outcome.PreparationFailure);
    Assert.Equal(UpdateCompletionEvidence.NoMutation,outcome.NativeResult?.CompletionEvidence);Assert.False(outcome.NativeResult!.ReconciliationRequired);
    Assert.Equal(item.BlockedReason,outcome.Message);
   }
  }
  if(phase=="before")Assert.Equal(0,backend.Prepares);
  await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ConfirmAsync(preparation,preparation.CreateConfirmation(),new Progress<BatchUpdateProgress>(),default));
  Assert.Equal(0,backend.Applies);
 }
 [Fact] public async Task CancellationFactChangesCanonicalReceiptAndCannotMakeAnItemReady()
 {
  var backend=new Backend("ready",false);var coordinator=new BatchUpdateCoordinator(backend);
  var issued=await coordinator.PrepareAsync([Row("A")],default);Assert.True(issued.Items.Single().Ready);
  var cancelled=issued with{Items=[issued.Items.Single() with{PreparationCancelled=true}]};
  Assert.False(cancelled.Items.Single().Ready);Assert.NotEqual(issued.Fingerprint,cancelled.Fingerprint);
  await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ConfirmAsync(cancelled,cancelled.CreateConfirmation(),new Progress<BatchUpdateProgress>(),default));
  var fresh=await coordinator.PrepareAsync([Row("A")],default);
  await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ConfirmAsync(issued,issued.CreateConfirmation(),new Progress<BatchUpdateProgress>(),default));
  Assert.True(fresh.Items.Single().Ready);Assert.Equal(0,backend.Applies);
 }
 [Fact] public void ARealFailureTakesPrecedenceEvenWhenCancellationIsRecorded()
 {
  var backend=new Backend("failure",true);var row=Row("A");
  var preparation=new BatchUpdatePreparation([new(row,null,backend.Failure.Message){PreparationFailure=backend.Failure,PreparationCancelled=true}],DateTimeOffset.UtcNow,true);
  var item=Assert.Single(preparation.Decline().Items);Assert.Equal(BatchItemDisposition.Blocked,item.Disposition);Assert.Same(backend.Failure,item.PreparationFailure);Assert.Equal(backend.Failure.Message,item.Message);Assert.Null(item.NativeResult);
 }
 [Fact] public async Task AllActualPreparationFailuresRemainBlockedAfterDecline()
 {
  var backend=new Backend("failure",true);var coordinator=new BatchUpdateCoordinator(backend);
  var preparation=await coordinator.PrepareAsync([Row("A"),Row("B")],default);var result=preparation.Decline();
  Assert.False(preparation.Cancelled);Assert.Equal(2,result.Items.Count);Assert.Equal(0,result.AttemptedCount);
  Assert.All(result.Items,item=>{Assert.Equal(BatchItemDisposition.Blocked,item.Disposition);Assert.Same(backend.Failure,item.PreparationFailure);Assert.Equal(backend.Failure.Message,item.Message);});Assert.Equal(0,backend.Applies);
 }
 [Fact] public void CancellationWordsAloneDoNotOverrideASafetyBlock()
 {
  var row=Row("A");var result=new BatchUpdatePreparation([new(row,null,"Preparation cancelled; no installer started.")],DateTimeOffset.UtcNow,true).Decline();
  Assert.Equal(BatchItemDisposition.Blocked,result.Items.Single().Disposition);Assert.Null(result.Items.Single().NativeResult);
 }
 [Theory][InlineData(false)][InlineData(true)]
 public async Task UnrequestedProviderCancellationRemainsAPreparationFailure(bool source)
 {
  var backend=new Backend(source?"source-unrequested":"unrequested",false);var coordinator=new BatchUpdateCoordinator(backend);
  var preparation=await coordinator.PrepareAsync([Row("A")],default);
  if(source)preparation=await coordinator.AcceptSourcesAsync(preparation,preparation.Items.ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint),default);
  Assert.False(preparation.Cancelled);var item=Assert.Single(preparation.Decline().Items);
  Assert.Equal(BatchItemDisposition.Blocked,item.Disposition);Assert.NotNull(item.PreparationFailure);Assert.Contains("Unrequested provider cancellation",item.PreparationFailure.Detail);Assert.Equal(0,backend.Applies);
 }
 static AppRow Row(string id)
 {
  var row=BatchElevationTests.Review().Row;return NativeScanFixture.Available(row with{Installed=row.Installed with{Identity=id,Name=id,ProductCode=id}});
 }
 sealed class Backend(string phase,bool withFailure):IAppUpdateBackend
 {
  public int Prepares,Applies;public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
  readonly TaskCompletionSource<AppUpdateReview> held=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public AppUpdatePreparationFailure Failure {get;}=AppUpdatePreparationFailure.FromException(new InvalidOperationException("Real fixture safety failure"),AppUpdatePreparationStage.InstalledIdentity);
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? accepted,CancellationToken ct)
  {
   Prepares++;
   if(phase=="failure"||withFailure&&row.Installed.Identity=="A")throw new AppUpdatePreparationException(Failure);
   if(phase=="unrequested"||phase=="source-unrequested"&&accepted is not null)throw new OperationCanceledException("Unrequested provider cancellation");
   if(phase=="held"||phase=="source-held"&&accepted is not null){Started.TrySetResult();return held.Task.WaitAsync(ct);}
   var terms=phase.StartsWith("source")?new[]{new UpdateAgreement("Source","Exact fixture source terms","")}:Array.Empty<UpdateAgreement>();
   return Task.FromResult(new AppUpdateReview(row,"Fixture",terms,[],terms.Length>0&&accepted is null,DateTimeOffset.UtcNow));
  }
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){Applies++;throw new InvalidOperationException("Preparation tests must never apply.");}
 }
}
