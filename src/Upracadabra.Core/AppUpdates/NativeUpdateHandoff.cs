namespace Upracadabra.Core.AppUpdates;
public static class NativeUpdateHandoff
{
 public static Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct,Func<Task<AppUpdateResult>> ordinary,ElevationBatchSession? elevated)
 {
  if(ct.IsCancellationRequested)return Task.FromResult(new AppUpdateResult(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true});
  if(!review.RequiresAdministratorApproval)return ordinary();
  return elevated is not null?elevated.ApplyAsync(review,progress,ct):Task.FromResult(new AppUpdateResult(false,"Administrator approval needs a fresh confirmed update. No installer started.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation,BatchStopRequested=true});
 }
}
