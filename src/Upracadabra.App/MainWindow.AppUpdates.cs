using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
 private readonly AppUpdateCoordinator appUpdates;
 private CancellationTokenSource? appUpdateCancellation;
 private bool allowMonitorClose,closePromptPending;
 private readonly AppUpdateMonitorLifetime monitorLifetime=new();
 private async void OnApplyAppUpdate(object sender,RoutedEventArgs e)
 {
  if(IsHarness||presentationOnly||ownUpdates.BlocksOtherUpdates||(sender as Button)?.DataContext is not AppRow row)return;
  if(row.OwnRelease is not null){await RunOwnInstallAsync(row);return;}
  if(!RowPresentation.CanReviewPublisher(row, DateTimeOffset.UtcNow) && !viewModel.CanApplyUpdate(row))return;
  await ReviewAndApplyAppUpdateAsync(row, appUpdates, individualAction: true);
 }
 private async Task ReviewAndApplyAppUpdateAsync(AppRow row,AppUpdateCoordinator updates,Func<AppUpdateReview,ModalContent>? reviewFactory=null, bool individualAction=false)
 {
  if(headerClosing||viewModel.IsUpdatingApp||viewModel.IsRefreshing||ownUpdates.BlocksOtherUpdates||ModalActive)return;
  var direct = individualAction && reviewFactory is null && viewModel.CanStartDirectly(row);
#if !STORE_PACKAGE
  var publisher = RowPresentation.CanReviewPublisher(row, DateTimeOffset.UtcNow);
  if (publisher)
  {
   if (IsHarness || presentationOnly || headerClosing || reviewFactory is not null) return;
   var action = AppDetailsAction.For(row, DateTimeOffset.UtcNow);
   if (action.Route != DetailRoute.PublisherSetup || !viewModel.CanUseDetailsAction(row, action)) return;
   if (!direct && !await ShowModalAsync(ModalContent.PublisherSetup(row))) return;
   if (headerClosing) return;
   if (!viewModel.CanUseDetailsAction(row, action))
   {
    await ShowErrorAsync("This update has changed. Select Check now to see the latest options.");
    return;
   }
  }
#endif
  using var command=viewModel.TryBeginUpdateCommand();if(command is null)return;
  if(viewModel.IsUpdatingApp||viewModel.IsRefreshing||ownUpdates.BlocksOtherUpdates)return;
  viewModel.SetAppUpdateBusy(true);((App)Application.Current).HasThirdPartyUpdateInProgress=true;appUpdateCancellation=new();lastBatchResult=null;BatchResultsButton.Visibility=Visibility.Collapsed;
  retainResults=false;approvedBatchKeys=null;
  ShowUpdateProgress(1,1,row.Installed.Name,new(AppUpdatePhase.Preparing));var attempted=false;BatchUpdateResult? single=null;AppRow? confirmedRow=null;
  BatchUpdateResult Outcome(AppUpdateResult result)=>new([new(row,BatchItemOutcome.Classify(result),result.Message,result,result.PreparationFailure){ConfirmedRow=confirmedRow}],attempted?1:0,result.Status=="Cancelled");
  AppUpdateResult NoStart()=>new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
  try
  {
#if !STORE_PACKAGE
   if (publisher)
   {
    confirmedRow = row;
    var publisherMonitor = StartUpdateProgress(row, 1);
    var setup = new Platform.Windows.AppUpdates.PublisherSetup(System.IO.Path.Combine(App.LocalDataDirectory(), "nvidia-setup"));
    attempted = true;
    var completed = await setup.RunAsync(row, new Progress<AppUpdateProgress>(
        state => ReportUpdateProgress(publisherMonitor, row, 1, 1, state)), appUpdateCancellation.Token);
    single = Outcome(completed);
    return;
   }
#endif
   var review=await updates.PrepareAsync(row,null,appUpdateCancellation.Token);
   DisplayedEffectsConsent? effects = null;
   if (!direct || !viewModel.CanStartPreparedUpdate(row, review))
   {
    var reviewedContent=reviewFactory?.Invoke(review)??ModalContent.Update(review);
    if(!await ShowPreparedReviewAsync(reviewedContent,async ct=>
    {
     review=await updates.PrepareAsync(row,review.SourceAgreements,ct);
     if(review.SourceConsentRequired)throw new InvalidOperationException("Source terms could not be verified.");
     ct.ThrowIfCancellationRequested();reviewedContent.SetReviews([new(review.Row,review,null)],review.Fingerprint);
    },appUpdateCancellation.Token)){single=Outcome(NoStart());return;}
    effects = reviewedContent.EffectsConsents.Values.SingleOrDefault();
   }
   if (headerClosing || appUpdateCancellation.IsCancellationRequested) { single=Outcome(NoStart());return; }
   confirmedRow=review.Row;
   var monitor=StartUpdateProgress(review.Row,1);
   attempted=true;
   var result=await updates.ConfirmAsync(review,review.Fingerprint,new Progress<AppUpdateProgress>(
       state=>ReportUpdateProgress(monitor,review.Row,1,1,state)),appUpdateCancellation.Token,effects);
   single=Outcome(result);
  }
  catch(OperationCanceledException)
  {single=Outcome(attempted?new(false,"The operation completion is unknown after cancellation. Wait before another update.","Cancelled"){ReconciliationRequired=true}:NoStart());}
  catch(Exception error)
  {
   var failure=AppUpdatePreparationFailure.FromException(error);
   single=new([new(row,BatchItemDisposition.Blocked,failure.Message,PreparationFailure:failure)],attempted?1:0,false);
  }
  finally
  {
   appUpdateCancellation.Dispose();appUpdateCancellation=null;AppUpdateProgressBar.Visibility=Visibility.Collapsed;CancelAppUpdateButton.Visibility=Visibility.Collapsed;
   viewModel.SetAppUpdateBusy(false);
   try
   {
   if(monitorLifetime.HoldsProcess){monitorLifetime.NativeOperationCompleted();Application.Current.Shutdown();}
   else if(single is not null)
   {
    command.Dispose();await FinishUpdateAsync(single);
   }
   }
   finally {EndUpdateProgress();((App)Application.Current).HasThirdPartyUpdateInProgress=false;if(!headerClosing)UpdateOwnPrompt();}
  }
 }
 private void OnCancelAppUpdate(object sender,RoutedEventArgs e)
 {
  if(activeUpdateProgress is { Checking:true }){StopCurrentStep();return;}
  if(ownInlineOperation&&ownUpdates.BlocksOtherUpdates){ownCancelRequested=true;ownUpdates.Cancel();CancelAppUpdateButton.IsEnabled=false;AppUpdateMessage.Text="Cancelling...";return;}
  if(appUpdateCancellation is null||appUpdateCancellation.IsCancellationRequested||!batchUpdateActive&&!inlineUpdateProgress.CanCancel)return;
  appUpdateCancellation.Cancel();CancelAppUpdateButton.IsEnabled=false;
  AppUpdateMessage.Text=batchUpdateActive&&!inlineUpdateProgress.CanCancel?"Cancelling after current installation completes...":"Cancelling...";
  if(activeUpdateProgress is { } monitor)
  {
   monitor.Stop.IsEnabled=false;
   monitor.Status.Text=AppUpdateMessage.Text;
   monitor.Guidance.Text="Wait for the current step to finish.";
  }
 }
 internal void DetachUpdateMonitor()
 {allowMonitorClose=true;monitorLifetime.MonitorClosed(viewModel.IsUpdatingApp);if(monitorLifetime.HoldsProcess)Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;}
}
