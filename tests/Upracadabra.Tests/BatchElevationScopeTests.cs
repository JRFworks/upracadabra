using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class BatchElevationScopeTests
{
 private sealed class ScopedBackend:IAppUpdateBackend,IConfirmedUpdateBatchBackend
 {
  public int Opens,Closes,Applies,Prepares,ConfirmedCount;public bool Active,CancelFresh;public AppUpdateResult? FirstOutcome;public TaskCompletionSource<AppUpdateResult>? Held;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)
  {Prepares++;if(CancelFresh&&Active)throw new OperationCanceledException(ct);return Task.FromResult(BatchElevationTests.Review(row.Installed.Identity));}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
  {Applies++;return !Active?Task.FromResult(new AppUpdateResult(false,"Missing confirmed scope","NoScope")):Held?.Task??Task.FromResult(FirstOutcome??new AppUpdateResult(true,"Verified","Ok"));}
  public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews){Opens++;ConfirmedCount=reviews.Count;Active=true;return new Lease(this);}
  private sealed class Lease(ScopedBackend owner):IAsyncDisposable{public ValueTask DisposeAsync(){owner.Active=false;owner.Closes++;return ValueTask.CompletedTask;}}
 }
 private sealed class RealAuthorityBackend:IAppUpdateBackend,IConfirmedUpdateBatchBackend
 {
  private ConfirmedUpdateBatch? authority;public int Applied;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>Task.FromResult(BatchElevationTests.Review(row.Installed.Identity)with{Row=row});
  public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews){authority=new(reviews);return EmptyUpdateBatchScope.Instance;}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
  {authority!.Claim(review.Fingerprint);Applied++;return Task.FromResult(new AppUpdateResult(true,"Verified fixture","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted});}
 }
 [Fact]public async Task OrdinaryQueueWithTwoScopesOfOneProductUsesRealBatchAuthority()
 {
  var first=BatchElevationTests.Review().Row;var second=NativeScanFixture.Available(first with{Installed=first.Installed with{Scope="machine"}});
  var backend=new RealAuthorityBackend();var coordinator=new BatchUpdateCoordinator(backend);
  var prepared=await coordinator.PrepareAsync([first,second],default);Assert.Equal(2,prepared.Items.Count);
  var result=await coordinator.ConfirmAsync(prepared,prepared.CreateConfirmation(),new Sink<BatchUpdateProgress>(),default);
  Assert.Equal(2,result.UpdatedCount);Assert.Equal(2,backend.Applied);
 }
 private sealed class Sink<T>:IProgress<T>{public void Report(T value){}}
 [Fact]public async Task SingleCreatesAndClosesOneScopeOnlyAfterExactConfirmation()
 {var b=new ScopedBackend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(BatchElevationTests.Review().Row,null,default);Assert.Equal(0,b.Opens);var result=await c.ConfirmAsync(r,r.Fingerprint,new Sink<AppUpdateProgress>(),default);Assert.True(result.VerifiedUpdated);Assert.Equal(1,b.ConfirmedCount);Assert.Equal(1,b.Opens);Assert.Equal(1,b.Closes);}
 [Fact]public async Task WholeQueueSharesOneScopeAndAllConfirmedIdentities()
 {var b=new ScopedBackend();var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([BatchElevationTests.Review().Row,BatchElevationTests.Review("Fixture.B").Row],default);Assert.Equal(0,b.Opens);var r=await c.ConfirmAsync(p,p.CreateConfirmation(),new Sink<BatchUpdateProgress>(),default);Assert.Equal(2,r.UpdatedCount);Assert.Equal(2,b.ConfirmedCount);Assert.Equal(1,b.Opens);Assert.Equal(1,b.Closes);}
 [Fact]public async Task BadConfirmationCannotOpenElevatedAuthority()
 {var b=new ScopedBackend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(BatchElevationTests.Review().Row,null,default);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,"different",new Sink<AppUpdateProgress>(),default));Assert.Equal(0,b.Opens);Assert.Equal(0,b.Applies);}
 [Fact]public async Task CancelledFreshPreparationClosesUnusedScopeWithoutHandoff()
 {var b=new ScopedBackend{CancelFresh=true};var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(BatchElevationTests.Review().Row,null,default);var result=await c.ConfirmAsync(r,r.Fingerprint,new Sink<AppUpdateProgress>(),default);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal(0,b.Applies);Assert.Equal(1,b.Closes);}
 [Fact]public async Task DeclinedBatchElevationStopsTheRemainingQueueWithoutGlobalUncertainty()
 {var b=new ScopedBackend{FirstOutcome=new(false,"Windows approval declined","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true}};var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([BatchElevationTests.Review().Row,BatchElevationTests.Review("Fixture.B").Row],default);var r=await c.ConfirmAsync(p,p.CreateConfirmation(),new Sink<BatchUpdateProgress>(),default);Assert.Equal(1,b.Applies);Assert.True(r.CancellationRequested);Assert.Equal(BatchItemDisposition.Cancelled,r.Items[1].Disposition);Assert.Equal(UpdateCompletionEvidence.NoMutation,r.Items[1].NativeResult!.CompletionEvidence);Assert.False(r.Items[0].NativeResult!.ReconciliationRequired);}
 [Fact]public async Task ScopeStaysUntilInFlightNativeCompletion()
 {var b=new ScopedBackend{Held=new(TaskCreationOptions.RunContinuationsAsynchronously)};var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(BatchElevationTests.Review().Row,null,default);using var token=new CancellationTokenSource();var task=c.ConfirmAsync(r,r.Fingerprint,new Sink<AppUpdateProgress>(),token.Token);token.Cancel();Assert.False(task.IsCompleted);Assert.Equal(0,b.Closes);b.Held.SetResult(new(true,"Verified","Ok"));Assert.True((await task).VerifiedUpdated);Assert.Equal(1,b.Closes);}
}
