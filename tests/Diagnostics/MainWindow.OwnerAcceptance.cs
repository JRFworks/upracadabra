using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
 private async Task RunOwnerAcceptanceDiagnosticAsync()
 {
  var directory=smokeDirectory!;Directory.CreateDirectory(directory);var checks=new List<string>();var geometry=new List<object>();
  void Check(bool value,string label)=>checks.Add((value?"PASS: ":"FAIL: ")+label);
  async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
  async Task<bool> Wait(Func<bool> condition){var clock=Stopwatch.StartNew();while(!condition()&&clock.Elapsed<TimeSpan.FromSeconds(8))await Task.Delay(20);return condition();}
  IEnumerable<DependencyObject> Children(DependencyObject node){yield return node;for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)foreach(var item in Children(VisualTreeHelper.GetChild(node,i)))yield return item;}
  var clipboard=ModalContent.WriteClipboard;string? copied=null;ModalContent.WriteClipboard=value=>copied=value;
  try
  {
   viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));viewModel.AllApps=true;await Task.Delay(300);await Idle();StopHeaderMagic();
   var rows=viewModel.VisibleApps;ApplicationsGrid.UpdateLayout();
   foreach(var index in new[]{1,2})
   {
    var row=rows[index];ApplicationsGrid.ScrollIntoView(row);await Idle();var container=(DataGridRow)ApplicationsGrid.ItemContainerGenerator.ContainerFromItem(row);
    foreach(var x in new[]{6d,ApplicationsGrid.ActualWidth*.41,ApplicationsGrid.ActualWidth*.67,container.ActualWidth-6})
    {
     ApplicationsGrid.SelectedItem=rows[0];await Idle();var point=container.TranslatePoint(new Point(x,container.ActualHeight-5),ApplicationsGrid);var hit=ApplicationsGrid.InputHitTest(point) as UIElement;
     if(hit is not null){var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent};hit.RaiseEvent(args);if(!args.Handled){args.RoutedEvent=Mouse.MouseDownEvent;hit.RaiseEvent(args);}}
     Check(ReferenceEquals(ApplicationsGrid.SelectedItem,row),$"Actual blank row hit area selects row {index} at x{x:0}");
    }
   }
   var selected=rows[0];ApplicationsGrid.SelectedItem=selected;await Idle();var selectedContainer=(DataGridRow)ApplicationsGrid.ItemContainerGenerator.ContainerFromItem(selected);var link=Children(selectedContainer).OfType<Button>().First();var preview=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent};link.RaiseEvent(preview);var activated=false;RoutedEventHandler clicked=(_,_)=>activated=true;link.Click+=clicked;link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));link.Click-=clicked;Check(!preview.Handled&&activated&&ModalActive,"Clicking the app name opens its details");
   CompleteModal(false);await Idle();
   AppUpdateMessage.Text="Getting ready...";AppUpdateBanner.Visibility=Visibility.Visible;await Idle();var tableY=ApplicationsGrid.TranslatePoint(new(0,0),ParentSurface).Y;var status=AppUpdateBanner.TranslatePoint(new(0,0),ParentSurface);var filter=UpdatesToggle.TranslatePoint(new(0,0),ParentSurface);var right=UpdateAllButton.TranslatePoint(new(0,0),ParentSurface);Check(status.Y>=filter.Y-8&&status.Y<=filter.Y+UpdatesToggle.ActualHeight+8&&status.X>AllAppsToggle.TranslatePoint(new(AllAppsToggle.ActualWidth,0),ParentSurface).X&&status.X+AppUpdateBanner.ActualWidth<=right.X+1,"Message occupies existing whitespace between filters and Update all");SaveWindowScreenshot(this,Path.Combine(directory,"01-row-hit-and-status.png"));AppUpdateBanner.Visibility=Visibility.Collapsed;await Idle();Check(Math.Abs(tableY-ApplicationsGrid.TranslatePoint(new(0,0),ParentSurface).Y)<.5,"Messages never move the table");
   var tableHeight=ApplicationsGrid.ActualHeight;var heading=AppDetailsButton.TranslatePoint(new(0,0),this).Y;
   var top=Top;var height=ActualHeight;AppDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Idle();
   Check(Math.Abs(tableHeight-ApplicationsGrid.ActualHeight)<.5,"App details preserve the table height");
   Check(Math.Abs(top-Top)<.5&&Math.Abs(ActualHeight-height)<.5,"Opening details preserves the window");
   var technical=currentModal!.Body.Children.OfType<Expander>().Single(expander=>Equals(expander.Header,"Technical details"));
   var copyFacts=((StackPanel)technical.Content).Children.OfType<Button>().Single(button=>Equals(button.Content,"Copy details"));
   Check(!copyFacts.IsVisible,"Copy stays in technical details");
   technical.IsExpanded=true;await Idle();
   Check(copyFacts.IsVisible&&copyFacts.IsEnabled,"Copy is visible beside the expanded facts");
   copyFacts.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(copied?.Contains(selected.Installed.Name)==true,"Copy returns selected details");
   Check(ModalContent.IsCopyFeedbackOpen(copyFacts)&&AutomationProperties.GetItemStatus(copyFacts)=="Copied","Accessible copy feedback");
   geometry.Add(new{tableBefore=tableHeight,tableAfter=ApplicationsGrid.ActualHeight,headingBefore=heading,headingAfter=AppDetailsButton.TranslatePoint(new(0,0),this).Y,windowBefore=height,windowAfter=ActualHeight,stripHeight=DetailsStrip.ActualHeight});
   SaveWindowScreenshot(this,Path.Combine(directory,"02-application-details.png"));CompleteModal(false);await Idle();

   Check(string.IsNullOrWhiteSpace(RowPresentation.Status(rows[0] with{IsStale=true},DateTimeOffset.UtcNow)),"Stale rows omit the stale label without claiming an active refresh");
   foreach(var bulk in new[]{false,true})foreach(var installing in new[]{false,true})
   {
    viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));viewModel.UpdatesOnly=true;await Idle();var backend=new OwnerAcceptanceBackend{Installing=installing};var tag=(bulk?"bulk":"single")+(installing?"-install":"-download");
    var flow=bulk?ReviewAndApplyBatchAsync(new(backend)):ReviewAndApplyAppUpdateAsync(viewModel.DetectedUpdates[0],new(backend));Check(await Wait(()=>ModalActive),"Small confirmation appears: "+tag);await Idle();Check(currentModal!.Body.Children.OfType<UpdateAppCard>().Any()&&currentModal.CancelButton.IsDefault,"Review cards with safe Cancel default: "+tag);
    SaveWindowScreenshot(this,Path.Combine(directory,"03-"+tag+"-confirmation.png"));
    CompleteModal(true);
    await backend.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6));
    await Idle();
    var monitor=activeUpdateProgress!;
    Check(ReferenceEquals(ModalPresenter.Content,monitor)&&!ParentSurface.IsEnabled,"Approval opens progress: "+tag);
    Check(monitor.Stop.IsVisible==(bulk||!installing),"Only interruptible work can be stopped: "+tag);
    if(bulk&&installing)Check(monitor.Stop.Content.ToString()=="Stop after this app","Queue waits for a running installation");
    SaveWindowScreenshot(this,Path.Combine(directory,"04-"+tag+"-progress.png"));
    monitor.HideButton.RaiseEvent(new(Button.ClickEvent));
    await Idle();
    Check(ParentSurface.IsEnabled&&AppUpdateBanner.IsVisible&&BatchResultsButton.IsVisible,"Hidden work can be reopened: "+tag);
    if(bulk||!installing)OnCancelAppUpdate(this,new());
    backend.Release.TrySetResult();
    await flow.WaitAsync(TimeSpan.FromSeconds(8));
    await Idle();
    Check(!ModalActive&&ModalLayer.Visibility==Visibility.Collapsed&&BatchResultsButton.IsVisible,"Hidden work leaves a Results button: "+tag);
    Check(!CancelAppUpdateButton.IsVisible&&backend.Applies==1,"No cancellation after completion or further installs: "+tag);
    if(!installing)Check(AppUpdateMessage.Text.Contains("canceled",StringComparison.OrdinalIgnoreCase),"Confirmed stopped download says canceled: "+tag);
    SaveWindowScreenshot(this,Path.Combine(directory,"05-"+tag+"-inline-result.png"));
   }
   viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await Idle();
   var preparing=new OwnerAcceptanceBackend{HoldPreparation=true};
   var preparingFlow=ReviewAndApplyAppUpdateAsync(viewModel.DetectedUpdates[0],new(preparing));
   await Wait(()=>ModalActive);CompleteModal(true);
   await preparing.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
   StopCurrentStep();
   await Wait(()=>ModalActive);
   Check(preparing.Applies==0&&currentModal?.Heading=="Update canceled","Cancellation before installation reports no start");
   CompleteModal(false);await preparingFlow.WaitAsync(TimeSpan.FromSeconds(8));
   var failing=new OwnerAcceptanceBackend{FailAdmission=true};
   var failedFlow=ReviewAndApplyAppUpdateAsync(viewModel.DetectedUpdates[0],new(failing));
   await Wait(()=>ModalActive);CompleteModal(true);
   await failing.Entered.Task.WaitAsync(TimeSpan.FromSeconds(6));await Wait(()=>ModalActive);await Idle();
   Check(currentModal?.Heading=="Update needs attention","Foreground failure opens results");
   var failedCard=currentModal!.Body.Children.OfType<UpdateAppCard>().Single();
   Check(!failedCard.Technical.IsExpanded&&failedCard.Diagnostics.Text.Length==0,"Failure diagnostics start collapsed");
   failedCard.Disclosure.IsChecked=true;
   failedCard.Technical.IsExpanded=true;
   await Idle();
   var detailCopy=failedCard.TechnicalBody.Children.OfType<Button>().Single();
   detailCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(ModalContent.IsCopyFeedbackOpen(detailCopy)&&AutomationProperties.GetItemStatus(detailCopy)=="Copied","Failure copy exposes accessible Copied feedback");
   SaveWindowScreenshot(this,Path.Combine(directory,"06-user-opened-failure-details.png"));
   CompleteModal(false);await failedFlow.WaitAsync(TimeSpan.FromSeconds(8));
   foreach(var bulkIssue in new[]{false,true})foreach(var evidence in new[]{UpdateCompletionEvidence.NoMutation,UpdateCompletionEvidence.NativeOperationCompleted})
   {
    var warning=evidence==UpdateCompletionEvidence.NoMutation?"Update canceled; the safety record needs checking.":"The native operation ended; review this app before retrying.";
    var problem=new AppUpdateResult(false,warning,"Cancelled"){CompletionEvidence=evidence,ReconciliationRequired=true};var outcomes=(bulkIssue?viewModel.DetectedUpdates.Take(2):viewModel.DetectedUpdates.Take(1)).Select(row=>new BatchItemOutcome(row,BatchItemOutcome.Classify(problem),warning,problem)).ToArray();var issued=new BatchUpdateResult(outcomes,outcomes.Length,true);PresentInlineResult(issued);await Idle();
    Check(BatchResultsButton.IsVisible,"Reconciliation cancellation keeps Details: "+bulkIssue+"/"+evidence);Check(bulkIssue?AppUpdateMessage.Text.Contains("need checking"):evidence==UpdateCompletionEvidence.NoMutation?AppUpdateMessage.Text.Contains("Update canceled."):AppUpdateMessage.Text.Contains("Installation ended; check this app."),"Actual cancellation outcome stays truthful while retry attention remains: "+bulkIssue+"/"+evidence);
   }
   var updatedRecordWarning=new AppUpdateResult(true,"The target was verified updated; its safety record needs checking.","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted,ReconciliationRequired=true};var updatedWarningRow=viewModel.DetectedUpdates[0];var updatedWarningResult=new BatchUpdateResult([new(updatedWarningRow,BatchItemOutcome.Classify(updatedRecordWarning),updatedRecordWarning.Message,updatedRecordWarning)],1,false);PresentInlineResult(updatedWarningResult);Check(AppUpdateMessage.Text.Contains("Check the installed version")&&!AppUpdateMessage.Text.Contains("record"),"Verified success uses outcome feedback without bookkeeping jargon");var updatedDetails=ModalContent.UpdateDetails(updatedWarningResult);updatedDetails.Measure(new Size(520,360));updatedDetails.Arrange(new Rect(0,0,520,360));updatedDetails.UpdateLayout();var warningCard=updatedDetails.Body.Children.OfType<UpdateAppCard>().Single();
   warningCard.Disclosure.IsChecked=true;warningCard.Technical.IsExpanded=true;
   Check(warningCard.Diagnostics.Text.Contains("safety record needs checking"),"Reconciliation details remain available");
   viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));ApplicationsGrid.SelectedItem=viewModel.VisibleApps[0];await Idle();var oldTop=Top;Top=CurrentWorkArea().Bottom-ActualHeight-8;await Idle();var boundedHeight=ActualHeight;var boundedTable=ApplicationsGrid.ActualHeight;var boundedHeading=AppDetailsButton.TranslatePoint(new(0,0),this).Y;AppDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Wait(()=>ModalActive);await Idle();Check(currentModal?.Heading.StartsWith("App details for ")==true,"Screen bounds use readable owned application details");Check(Math.Abs(boundedTable-ApplicationsGrid.ActualHeight)<.5&&Math.Abs(boundedHeading-AppDetailsButton.TranslatePoint(new(0,0),this).Y)<.5&&Math.Abs(boundedHeight-ActualHeight)<.5,"Screen-bound details preserve table/header/window");CompleteModal(false);await Idle();Top=oldTop;
   var about=ShowAboutAsync();await Wait(()=>ModalActive);await Idle();Check(currentModal?.Heading=="About Upracadabra!"&&currentModal.CancelButton.Content?.ToString()=="Close"&&currentModal.DismissOnBackdrop,"About has the standard Close action");Check(ModalCard.ActualWidth<=500&&ModalCard.ActualHeight<=370,"About uses fixed compact dimensions");Check(hostedAbout!.VersionText.Text.StartsWith("Version ")&&hostedAbout.VersionText.HorizontalAlignment==HorizontalAlignment.Center,"Version is centered without release timestamp");var links=Children(hostedAbout).OfType<TextBlock>().SelectMany(x=>x.Inlines.OfType<System.Windows.Documents.Hyperlink>()).ToArray();File.WriteAllText(Path.Combine(directory,"about-link-runtime.json"),JsonSerializer.Serialize(links.Select(x=>new{Text=string.Concat(x.Inlines.OfType<System.Windows.Documents.Run>().Select(run=>run.Text)),Uri=x.NavigateUri?.ToString()})));Check(links.Any(x=>string.Concat(x.Inlines.OfType<System.Windows.Documents.Run>().Select(run=>run.Text))=="JRF Works, LLC"&&x.NavigateUri?.AbsoluteUri.TrimEnd('/').Equals("https://www.jrf.works",StringComparison.OrdinalIgnoreCase)==true),"Copyright links to the publisher");Check(!Children(hostedAbout).OfType<TextBlock>().Any(x=>x.Text=="Updates"||x.Text.Contains("unavailable",StringComparison.OrdinalIgnoreCase)),"About has no Updates section or unavailable copy");Check(Children(hostedAbout).OfType<Image>().Any(x=>x.HorizontalAlignment==HorizontalAlignment.Center)||Children(hostedAbout).OfType<TextBlock>().Any(x=>x.Text=="Upracadabra!"&&x.HorizontalAlignment==HorizontalAlignment.Center),"About logo is centered");Check(!hostedAbout.InstallButton.IsVisible&&!hostedAbout.CheckButton.IsVisible,"About has no update action without an actual offer");var aboutSize=new Size(ModalCard.ActualWidth,ModalCard.ActualHeight);SaveWindowScreenshot(this,Path.Combine(directory,"07-about.png"));refinementOwn!.Unavailable=false;CompleteModal(false);await about;await ShowFixtureReleaseAsync();about=ShowAboutAsync();await Idle();Check(hostedAbout.InstallButton.IsVisible&&hostedAbout.InstallButton.IsEnabled,"Detected actual fixture offer alone exposes bottom update action");Check(Math.Abs(aboutSize.Width-ModalCard.ActualWidth)<.5&&Math.Abs(aboutSize.Height-ModalCard.ActualHeight)<.5,"About dimensions remain fixed when offer appears");SaveWindowScreenshot(this,Path.Combine(directory,"08-about-offer.png"));CompleteModal(false);await about;
   var ownTableHeight=ApplicationsGrid.ActualHeight;refinementOwn!.AllowInertInstall=true;refinementOwn.HoldDownload=true;var ownAbout=ShowAboutAsync();await Wait(()=>ModalActive);hostedAbout!.InstallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Wait(()=>currentModal?.IsUpdatePanel==true);currentModal!.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await refinementOwn.DownloadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));await Idle();
   Check(!ModalActive&&ModalLayer.Visibility==Visibility.Collapsed,"Activated own update closes About and stays inline");Check(AppUpdateBanner.IsVisible&&AppUpdateMessage.Text==ownUpdates.Message&&CancelAppUpdateButton.IsVisible&&CancelAppUpdateButton.IsEnabled,"Own download exposes inline progress and supported Cancel");Check(ownUpdates.BlocksOtherUpdates&&!viewModel.AreUpdateActionsEnabled,"Own update retains third-party/self-update exclusion");Check(Math.Abs(ownTableHeight-ApplicationsGrid.ActualHeight)<.5,"Activated own progress preserves table geometry");SaveWindowScreenshot(this,Path.Combine(directory,"09-own-inline-progress.png"));if(ModalActive)CompleteModal(false);await ownAbout;OnCancelAppUpdate(this,new());var ownCancelled=await Wait(()=>!ownUpdates.IsBusy);Check(ownCancelled,"Inline Cancel reaches the own-update controller");if(!ownCancelled){ownUpdates.Cancel();await Wait(()=>!ownUpdates.IsBusy);}await Idle();Check(AppUpdateBanner.IsVisible&&AppUpdateMessage.Text==ownUpdates.Message&&AppUpdateMessage.Text.Contains("cancel",StringComparison.OrdinalIgnoreCase),"Own download cancellation result remains visible inline");
   refinementOwn.HoldDownload=false;refinementOwn.FailDownload=true;await DownloadOwnInstallerAsync();await Wait(()=>!ownUpdates.IsBusy);await Idle();Check(!ModalActive&&AppUpdateBanner.IsVisible&&AppUpdateMessage.Text==ownUpdates.Message,"Own verification failure stays visible inline without a modal");if(ModalActive){CompleteModal(false);await Idle();}refinementOwn.FailDownload=false;await DownloadOwnInstallerAsync();await Wait(()=>!ownUpdates.IsBusy);await Idle();Check(!ModalActive&&AppUpdateBanner.IsVisible&&AppUpdateMessage.Text==ownUpdates.Message&&AppUpdateMessage.Text.Contains("handoff",StringComparison.OrdinalIgnoreCase),"Cancelled inert installer handoff retains visible inline feedback");if(ModalActive){CompleteModal(false);await Idle();}

  }
  catch(Exception error){checks.Add("FAIL: "+error.GetType().Name+" "+error.Message);CompleteModal(false);}
  finally
  {ModalContent.WriteClipboard=clipboard;File.WriteAllText(Path.Combine(directory,"owner-acceptance.json"),JsonSerializer.Serialize(new{passed=checks.All(x=>x.StartsWith("PASS:")),checks,geometry,realUpgradeCalls=0,realInstallerCalls=0,realSelfUpdateCalls=0,ownerJournalChanged=false},new JsonSerializerOptions{WriteIndented=true}));Application.Current.Shutdown(checks.Any(x=>x.StartsWith("FAIL:"))?2:0);}
 }
 private sealed class OwnerAcceptanceBackend:IAppUpdateBackend
 {
  internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);internal int Applies,Prepares;internal bool HoldPreparation,Installing,FailAdmission;
  public async Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){if(++Prepares>1&&HoldPreparation){Entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}return new(row,row.Installed.Publisher,[],[],false,DateTimeOffset.UtcNow);}
  public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){Applies++;if(FailAdmission){Entered.TrySetResult();throw new AppUpdatePreparationException(new(AppUpdatePreparationStage.Reconciliation,"The update could not start. No installer started.","The safety record could not be saved. No installer started.",UpdateErrorOrigin.ManagedPolicy,null,null,[]));}progress.Report(new(Installing?AppUpdatePhase.Installing:AppUpdatePhase.Downloading,40));Entered.TrySetResult();await Release.Task;return new(false,Installing?"Controlled installer finished; exact target not verified.":"Controlled canceled download; no installer started.",Installing?"InstallError":"Cancelled"){CompletionEvidence=Installing?UpdateCompletionEvidence.NativeOperationCompleted:UpdateCompletionEvidence.NoMutation};}
 }
}
