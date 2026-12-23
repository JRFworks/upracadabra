using System.Windows;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.App;
public partial class MainWindow
{
 private readonly BatchUpdateCoordinator batchUpdates;
 private bool batchUpdateActive;
 private BatchUpdateResult? lastBatchResult;
 private IReadOnlySet<string>? approvedBatchKeys;
 private async void OnUpdateAll(object sender, RoutedEventArgs e)
 {
  if (IsHarness || presentationOnly || headerClosing || ownUpdates.BlocksOtherUpdates || ModalActive || displayedPlan is null) return;
  await RunPlanAsync(displayedPlan, batchUpdates, appUpdates);
 }

 private async Task RunPlanAsync(UpdatePlan displayed, BatchUpdateCoordinator batch, AppUpdateCoordinator single)
 {
  if (ModalActive || headerClosing || ownUpdates.BlocksOtherUpdates) return;
  var rows = viewModel.ResolvePlan(displayed);
  if (rows.Count == 1)
  {
   var row = rows[0];
   if (viewModel.CanApplyUpdate(row)) await ReviewAndApplyAppUpdateAsync(row, single);
   return;
  }
  if (rows.Count > 1) await ReviewAndApplyBatchAsync(batch, requested: displayed);
 }

 private async Task ReviewAndApplyBatchAsync(BatchUpdateCoordinator updates,
     Func<BatchUpdatePreparation,bool,ModalContent>? reviewFactory=null, UpdatePlan? requested=null)
 {
  if (!viewModel.CanStartBatch || ownUpdates.BlocksOtherUpdates || ModalActive) return;
  var plan = requested ?? viewModel.Plan;
  var rows = viewModel.ResolvePlan(plan).ToArray();
  if (rows.Length < 2) return;
  using var command=viewModel.TryBeginUpdateCommand();if(command is null)return;
  if(viewModel.IsUpdatingApp||viewModel.IsRefreshing||ownUpdates.BlocksOtherUpdates)return;
  batchUpdateActive=true;viewModel.SetAppUpdateBusy(true);((App)Application.Current).HasThirdPartyUpdateInProgress=true;appUpdateCancellation=new();lastBatchResult=null;BatchResultsButton.Visibility=Visibility.Collapsed;
  retainResults=false;approvedBatchKeys=null;
  ShowUpdateProgress(1,rows.Length,rows[0].Installed.Name,new(AppUpdatePhase.Preparing));

  try
  {
   var preparing=appUpdateCancellation;
   var progress=new Progress<BatchUpdateProgress>(state=>{if(activeUpdateProgress is null&&ReferenceEquals(preparing,appUpdateCancellation))ShowUpdateProgress(state.Position,state.TotalCount,state.Row.Installed.Name,state.Progress);});
   var preparation=await updates.PrepareAsync(rows,appUpdateCancellation.Token,progress);
   if(preparation.Cancelled){lastBatchResult=preparation.Decline();return;}
   var reviewedContent=reviewFactory?.Invoke(preparation,preparation.NeedsSourceConsent)??ModalContent.Batch(preparation, plan.OrderedRows);
   if(!await ShowPreparedReviewAsync(reviewedContent,async ct=>
   {
    preparation=await updates.AcceptSourcesAsync(preparation,reviewedContent.Consent,ct,progress);
    if(preparation.Cancelled||preparation.NeedsSourceConsent)throw new InvalidOperationException("Source terms could not be verified.");
    ct.ThrowIfCancellationRequested();reviewedContent.SetReviews(preparation.Items,preparation.Fingerprint);
   },appUpdateCancellation.Token)){lastBatchResult=preparation.Decline();return;}
   var legalAcceptances=reviewedContent.CaptureLegalAcceptances().ToDictionary(x=>x.ItemKey,StringComparer.Ordinal);
   var approved=preparation.Items.Where(item=>item.Ready).ToArray();
   if(approved.Length==0){lastBatchResult=preparation.Decline();return;}
   approvedBatchKeys=approved.Select(item=>item.Key).ToHashSet(StringComparer.Ordinal);
   var monitor=StartUpdateProgress(approved[0].Review!.Row,approved.Length,approved.Select(x=>x.Review!.Row).ToArray());
   // Coordinator positions also include blocked entries. Only the reviewed targets count here.
   var positions=approved.Select((item,index)=>(item.Key,Position:index+1,Row:item.Review!.Row)).ToDictionary(x=>x.Key);
   var installing=new Progress<BatchUpdateProgress>(state=>
   {
    if(positions.TryGetValue(Core.Inventory.InstalledInstanceKey.For(state.Row.Installed),out var member))
        ReportUpdateProgress(monitor,member.Row,member.Position,approved.Length,state.Progress);
   });
   lastBatchResult=await updates.ConfirmAsync(preparation,preparation.CreateConfirmation(),installing,appUpdateCancellation.Token,(legal,ct)=>
   {
    ct.ThrowIfCancellationRequested();
    var accepted=legalAcceptances.Remove(legal.ItemKey,out var receipt)&&receipt.QueueFingerprint==legal.QueueFingerprint&&receipt.ReviewFingerprint==legal.ReviewFingerprint?receipt:null;
    return Task.FromResult(accepted);
   },reviewedContent.EffectsConsents);
  }
  catch(OperationCanceledException)
  {lastBatchResult??=new(rows.Select(row=>new BatchItemOutcome(row,BatchItemDisposition.Uncertain,"Completion is unknown after cancellation. Wait before another update.")).ToArray(),0,true);}
  catch(Exception error)
  {var failure=AppUpdatePreparationFailure.FromException(error);lastBatchResult=new(rows.Select(row=>new BatchItemOutcome(row,BatchItemDisposition.Blocked,failure.Message,PreparationFailure:failure)).ToArray(),0,false);}
  finally
  {
   appUpdateCancellation.Dispose();appUpdateCancellation=null;batchUpdateActive=false;AppUpdateProgressBar.Visibility=Visibility.Collapsed;CancelAppUpdateButton.Visibility=Visibility.Collapsed;
   viewModel.SetAppUpdateBusy(false);
   try
   {
   if(monitorLifetime.HoldsProcess){monitorLifetime.NativeOperationCompleted();Application.Current.Shutdown();}
   else if(lastBatchResult is not null){command.Dispose();await FinishUpdateAsync(lastBatchResult);}
   }
   finally {EndUpdateProgress();((App)Application.Current).HasThirdPartyUpdateInProgress=false;if(!headerClosing)UpdateOwnPrompt();}
  }
 }
 private async void OnBatchResults(object sender,RoutedEventArgs e)
 {
  if(ModalActive)return;
  if(activeUpdateProgress is { } monitor){monitor.Hidden=false;PresentUpdateProgress();return;}
  if(lastBatchResult is not null&&!viewModel.RefreshOperationActive&&!viewModel.IsUpdatingApp)
  {
   await ShowResultsAsync(lastBatchResult);
   retainResults=false;
   AppUpdateBanner.Visibility=Visibility.Collapsed;
  }
 }
}
