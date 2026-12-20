using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
namespace Upracadabra.App;
public partial class MainWindow
{
    private sealed class OutcomeInventory(InstalledApp app):IInventoryReader
    {public int Calls;public InstalledApp App=app;public InstalledApp? First=null;public Task<InventorySnapshot> ReadAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();var current=Calls++==0?First??App:App;return Task.FromResult(new InventorySnapshot([current],[],DateTimeOffset.UtcNow));}}
    private sealed class OutcomeResolver(CatalogResult catalog):ICatalogResolver
    {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog with{Relation=VersionRelation.Equal,CheckedAt=DateTimeOffset.UtcNow,InstalledCopy=catalog.Latest is {} target?OwnerOutcomeFixtures.NativeCopy(app,target):catalog.InstalledCopy,NativeBinding=catalog.NativeBinding is {} binding?binding with{InstalledVersion=app.InstalledVersion}:null});}
 private sealed class RefreshProbeInventory:IInventoryReader
 {
  internal TaskCompletionSource<InventorySnapshot> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);internal int Calls;
  public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;return Result.Task;}
 }
 private sealed class RefreshProbeDependency:IDependencyReconciliation
 {
  internal TaskCompletionSource<DependencyReconciliationState> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);internal CancellationToken Token;
  public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct){Token=ct;return Result.Task;}
 }
 private sealed class RefreshProbeResolver(CatalogResult original):ICatalogResolver
 {
  internal TaskCompletionSource? Hold;
  public async Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)
  {if(Hold is not null)await Hold.Task.WaitAsync(ct);return original with{CheckedAt=DateTimeOffset.UtcNow,Relation=VersionRelation.Equal,InstalledCopy=OwnerOutcomeFixtures.NativeCopy(app,original.Latest!)};}
 }
 private async Task RunRefreshAcceptanceAsync(string directory,List<string> checks,List<object> geometry)
 {
  void Check(bool pass,string text)=>checks.Add((pass?"PASS: ":"FAIL: ")+"Refresh: "+text);
  async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
  async Task Wait(Func<bool> ready){for(var i=0;i<150&&!ready();i++)await Task.Delay(20);if(!ready())throw new TimeoutException("Held refresh fixture did not reach its next state.");await Idle();}
  IEnumerable<DependencyObject> Children(DependencyObject node){yield return node;for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)foreach(var child in Children(VisualTreeHelper.GetChild(node,i)))yield return child;}
  var app=(App)Application.Current;var row=MockupRows().Single(x=>x.Installed.Name=="IrfanView");
  var inventory=new RefreshProbeInventory();var dependency=new RefreshProbeDependency();var resolver=new RefreshProbeResolver(row.Catalog);TaskCompletionSource? catalogHold=null;
  var cache=new SnapshotCache(Path.Combine(directory,"refresh-synthetic-cache"));
  var vm=new MainWindowViewModel(new RefreshCoordinator(inventory,resolver,refreshCatalog:ct=>catalogHold?.Task.WaitAsync(ct)??Task.CompletedTask),cache,dependency:dependency){UpdatesOnly=true};
  var longWarning="Synthetic retained coverage warning: one unavailable source did not erase the existing application information. This deliberately long warning checks wrapping and stable table bounds during refresh.";
  vm.SetSnapshot(new([row],[longWarning],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
  var window=new MainWindow(vm,null,null,CreateRefinementController(),presentationOnly:true){Width=Width,Height=Height};window.Show();await Idle();
  if(app.OwnerUiProfile=="minimum"){window.Width=780;window.Height=540;await Idle();}
  object Bounds(string state)
  {
   window.UpdateLayout();var at=window.ApplicationsGrid.TranslatePoint(new(0,0),window);
   var record=new{State=state,WindowWidth=window.ActualWidth,WindowHeight=window.ActualHeight,window.Left,window.Top,TableX=at.X,TableY=at.Y,TableWidth=window.ApplicationsGrid.ActualWidth,TableHeight=window.ApplicationsGrid.ActualHeight,DetailsAvailable=window.AppDetailsButton.IsVisible,DetailsHeight=window.DetailsStrip.ActualHeight,Selected=vm.SelectedKey,Search=vm.SearchText,vm.UpdatesOnly,Items=window.ApplicationsGrid.Items.Count,Phase=vm.RefreshPhaseMessage,Modal=window.ModalPresenter.Content?.GetType().Name,CanCancel=vm.CanCancelRefresh};geometry.Add(record);return record;
  }
  async Task Capture(string name){await Idle();Bounds(name);SaveWindowScreenshot(window,Path.Combine(directory,name+".png"));}
  void PressKey(Key key){var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window)!,Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};window.OnKeyDown(window,e);Check(e.Handled,"consumes "+key);}
  void Fit(string label)
  {
   var content=window.refreshContent!;var point=content.CancelButton.TranslatePoint(new(0,0),window);
   Check(point.Y>=0&&point.Y+content.CancelButton.ActualHeight<=window.ActualHeight&&content.CancelButton.ActualWidth>0,label+" action reachable within host");
   var peer=UIElementAutomationPeer.CreatePeerForElement(content.Phase);
   Check(peer?.GetName()==vm.RefreshPhaseMessage&&AutomationProperties.GetLiveSetting(content.Phase)==AutomationLiveSetting.Polite,label+" actual phase peer name matches polite live text");
   Check(!Children(content).OfType<ProgressBar>().Any()&&Children(content).OfType<Button>().Count()==1,label+" has one action and no pretend percentage/progress bar");
   Check(window.refreshRotation is null,label+" no competing refresh rotation");
  }
  try
  {
   window.RefreshButton.Focus();var preflight=vm.RefreshAsync();await Idle();var owner=window.refreshContent;
   Check(owner is not null&&vm.RefreshPhaseMessage=="Checking App Installer status..."&&!vm.IsRefreshing,"owns held preflight before inventory");
   Check(owner!.CancelButton.IsKeyboardFocused&&!window.ParentSurface.IsEnabled,"initial Cancel focus and disabled underlying interaction");
   Fit("preflight");await Capture("refresh-preflight");
   PressKey(Key.F5);PressKey(Key.Tab);Check(ReferenceEquals(owner,window.refreshContent)&&inventory.Calls==0,"F5 and Tab retain one owner");
   PressKey(Key.Escape);PressKey(Key.Escape);await preflight;
   Check(!vm.RefreshOperationActive&&window.refreshContent is null&&inventory.Calls==0&&!dependency.Token.IsCancellationRequested,"preflight repeated cancellation stops only waiter");
   dependency.Result.TrySetResult(new(false,"Ready",[]));await vm.CheckDependencyAsync();await Idle();
   Check(window.refreshContent is null&&inventory.Calls==0,"late shared dependency cannot reopen cancelled owner");

   // Keep search, sort, selection, expanded details and a scrolled table fixed while model facts change.
   var many=Enumerable.Range(0,35).Select(i=>OwnerOutcomeFixtures.NativeAvailable(row with{Installed=row.Installed with{Identity="fixture-refresh-"+i,ProductCode="fixture-refresh-"+i,Name="Fixture app "+i.ToString("00")}})).ToArray();
   vm.SetSnapshot(new(many,[longWarning],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));vm.SearchText="Fixture";vm.SetSort(AppSortColumn.Name,true);vm.SelectedKey=MainWindowViewModel.RowKey(many[12]);await Idle();
   window.ApplicationsGrid.ScrollIntoView(many[12]);window.AppDetailsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Idle();
   // Dismiss the owned modal before exercising scan and cancellation.
   if(window.ModalActive){window.CompleteModal(false);await Idle();}
   var tableScroll=Children(window.ApplicationsGrid).OfType<ScrollViewer>().First();tableScroll.ScrollToVerticalOffset(8);await Idle();
   var before=window.ApplicationsGrid.TranslatePoint(new(0,0),window);var beforeHeight=window.ApplicationsGrid.ActualHeight;var beforeWindow=window.ActualHeight;var beforeAvailable=window.AppDetailsButton.IsVisible;var beforeOffset=tableScroll.VerticalOffset;var beforeItems=window.ApplicationsGrid.ItemsSource;Bounds("refresh-geometry-before");
   // Cancel a real inventory wait, then retry with the same retained view and details.
   window.RefreshButton.Focus();var retainedAt=vm.LastCheckedAt;var retainedRows=vm.VisibleApps.ToArray();var selected=vm.SelectedKey;
   var cancelled=vm.RefreshAsync();await Wait(()=>inventory.Calls==1);window.refreshContent!.CancelButton.RaiseEvent(new(Button.ClickEvent));await cancelled;await Idle();
   Check(vm.RefreshMessage=="Refresh cancelled"&&vm.LastCheckedAt==retainedAt&&vm.VisibleApps.SequenceEqual(retainedRows)&&vm.SelectedKey==selected&&vm.SearchText=="Fixture"&&vm.UpdatesOnly,"inventory cancellation retains exact rows, observation time, filters, sort and selection");
   Check(window.RefreshButton.IsKeyboardFocused&&window.AppDetailsButton.IsVisible==beforeAvailable&&Math.Abs(window.ActualHeight-beforeWindow)<.1&&window.ApplicationsGrid.TranslatePoint(new(0,0),window)==before&&Math.Abs(window.ApplicationsGrid.ActualHeight-beforeHeight)<.1&&tableScroll.VerticalOffset==beforeOffset,"cancel restores invoker focus and retains table/window/details/scroll geometry");
   Check(vm.AutomaticUpdateCount==35&&vm.CanApplyUpdate(retainedRows[0]),"fresh retained actions resume only after cancellation");await Capture("refresh-retained-cancelled");
   inventory.Result.TrySetResult(new([],[],DateTimeOffset.UtcNow));inventory.Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
   catalogHold=new(TaskCreationOptions.RunContinuationsAsynchronously);resolver.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
   var run=vm.RefreshAsync();await Wait(()=>inventory.Calls==2);owner=window.refreshContent;
   Check(vm.RefreshPhaseMessage=="Reading installed applications...","inventory phase describes held provider");
   Check(ReferenceEquals(beforeItems,window.ApplicationsGrid.ItemsSource)&&!vm.AreUpdateActionsEnabled,"visual projection retained while actual model actions are invalidated");
   await Capture("refresh-inventory");Fit("inventory");
   refinementOwn!.Unavailable=false;await window.ownUpdates.CheckAsync();await window.RunOwnInstallAsync();
   Check(!window.ownUpdates.BlocksOtherUpdates&&!window.ownInlineOperation&&ReferenceEquals(owner,window.refreshContent),"programmatic own-update entry cannot displace active refresh");
   Check(window.ApplicationsGrid.TranslatePoint(new(0,0),window)==before&&Math.Abs(window.ApplicationsGrid.ActualHeight-beforeHeight)<.1&&Math.Abs(window.ActualHeight-beforeWindow)<.1&&window.AppDetailsButton.IsVisible==beforeAvailable&&tableScroll.VerticalOffset==beforeOffset,"table/window/details/scroll unchanged under inventory owner");
   var priorReduced=app.ReducedMotionPreview;var priorContrast=app.HighContrastPreview;
   app.ReducedMotionPreview=true;window.UpdateSummary();Check(!owner!.MotionRunning,"mid-refresh reduced motion stops activity");app.ReducedMotionPreview=priorReduced;
   app.HighContrastPreview=true;app.ApplyAccessibilityColors();window.UpdateSummary();Check(!owner.MotionRunning,"mid-refresh high contrast stops activity");app.HighContrastPreview=priorContrast;app.ApplyAccessibilityColors();window.UpdateSummary();
   window.OnPauseMagic(window,new());Check(!owner.MotionRunning,"Pause magic stops refresh activity");window.OnPauseMagic(window,new());
   window.Hide();await Idle();Check(!owner.MotionRunning,"hidden host stops activity");window.Show();window.WindowState=WindowState.Minimized;await Idle();Check(!owner.MotionRunning,"minimized host stops activity");window.WindowState=WindowState.Normal;await Idle();
   Check(ReferenceEquals(owner,window.refreshContent)&&Math.Abs(window.ActualHeight-beforeWindow)<.1,"restore retains owner and programmatic window geometry");
   inventory.Result.TrySetResult(new([row.Installed with{InstalledVersion=row.Catalog.Latest!.Version}],[],DateTimeOffset.UtcNow));await Wait(()=>vm.RefreshPhaseMessage=="Refreshing public catalog metadata...");await Capture("refresh-catalog");
   catalogHold.TrySetResult();await Wait(()=>vm.RefreshPhaseMessage=="Comparing installed and available versions...");await Capture("refresh-comparing");
   var cacheGate=(SemaphoreSlim)typeof(SnapshotCache).GetField("writes",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(cache)!;await cacheGate.WaitAsync();
   resolver.Hold.TrySetResult();await Wait(()=>vm.RefreshPhaseMessage=="Updating the application list...");
   Check(ReferenceEquals(owner,window.refreshContent)&&!owner.CancelButton.IsEnabled,"one owner holds noncancellable cache and projection commit");PressKey(Key.Escape);await Capture("refresh-publication");
   Check(window.ApplicationsGrid.TranslatePoint(new(0,0),window)==before&&Math.Abs(window.ActualHeight-beforeWindow)<.1&&window.AppDetailsButton.IsVisible==beforeAvailable,"publication wait retains exact table/window/details bounds");
   cacheGate.Release();await run;await Idle();Bounds("refresh-geometry-after");
   Check(!vm.RefreshOperationActive&&window.refreshContent is null&&!window.AppDetailsButton.IsVisible&&window.ApplicationsGrid.Items.Count==0,"true disappearing selected row settles once at terminal publication");

   // Existing content keeps ownership; legitimate refresh waits for handoff, and queued error waits for refresh.
   foreach(var label in new[]{"About","Results","Decision"})
   {
    inventory.Result=new(TaskCreationOptions.RunContinuationsAsynchronously);vm.SearchText="";vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
    var existing=label=="Decision"?ModalContent.Update(new(row,"Fixture",[],[],false,DateTimeOffset.UtcNow)):new ModalContent(label,no:"Close",confirmation:false);
    var dialog=label=="About"?window.ShowAboutAsync():window.ShowModalAsync(existing);await Idle();existing=window.currentModal!;var request=vm.RefreshAsync();await Idle();
    Check(ReferenceEquals(window.ModalPresenter.Content,existing)&&window.refreshContent is null,label+" is never overwritten by refresh");
    window.CompleteModal(false);await dialog;await Idle();Check(window.refreshContent is not null&&window.currentModal is null,label+" hands host to deferred refresh");
    if(label=="Decision")await Capture("refresh-after-decision");
    var error=window.ShowErrorAsync("Synthetic error after refresh.","No external operation occurred.");await Idle();Check(window.refreshContent is not null,"queued error cannot stack with refresh");
    vm.CancelRefresh();await request;await Wait(()=>window.currentModal is not null);
    Check(window.refreshContent is null&&ReferenceEquals(window.ModalPresenter.Content,window.currentModal)&&window.currentModal!.Heading=="Couldn\u2019t complete this action"&&window.currentModal.Body.Children.OfType<TextBlock>().Any(x=>x.Text=="Synthetic error after refresh."), "old refresh cleanup cannot close newer error owner");
    geometry.Add(new{State="error-handoff-"+label,Heading=window.currentModal?.Heading,RefreshOwned=window.refreshContent is not null,HostMatches=ReferenceEquals(window.ModalPresenter.Content,window.currentModal)});
    window.CompleteModal(false);await error;
    inventory.Result.TrySetResult(new([],[],DateTimeOffset.UtcNow));await Idle();Check(window.refreshContent is null,"late provider cannot reopen owner");
   }
   inventory.Result=new(TaskCreationOptions.RunContinuationsAsynchronously);var closing=vm.RefreshAsync();await Idle();window.Close();await closing;Check(!vm.RefreshOperationActive&&window.refreshContent is null,"close cancels and cleans owner without confirmation");
  }
  finally{vm.StopDependencyChecks();window.Close();}

  // First scan cancellation offers a real keyboard-accessible retry, with no completed-inventory claim.
  var firstInventory=new RefreshProbeInventory();var firstVm=new MainWindowViewModel(new RefreshCoordinator(firstInventory,new RefreshProbeResolver(row.Catalog)));
  var firstHost=new MainWindow(firstVm,null,null,CreateRefinementController(),presentationOnly:true){Width=Width,Height=Height};firstHost.Show();await Idle();
  if(app.OwnerUiProfile=="minimum"){firstHost.Width=780;firstHost.Height=540;await Idle();}
  try
  {
   var initial=firstVm.RefreshAsync();await Wait(()=>firstInventory.Calls==1);firstHost.refreshContent!.CancelButton.RaiseEvent(new(Button.ClickEvent));await initial;await Idle();
   var retry=firstHost.RetryScanButton;var at=retry.TranslatePoint(new(0,0),firstHost);
   Check(firstVm.LastCheckedAt is null&&firstHost.EmptyText.Text=="Scan cancelled"&&retry.IsVisible&&retry.IsEnabled&&retry.IsKeyboardFocused,"cancelled first scan shows Scan cancelled with focused Try again");
   Check(at.Y>=0&&at.Y+retry.ActualHeight<=firstHost.ActualHeight&&UIElementAutomationPeer.CreatePeerForElement(retry)?.GetName()=="Try again: scan installed applications","first retry action fits and exposes its scan purpose");
   geometry.Add(new{State="first-scan-cancelled",firstHost.ActualWidth,firstHost.ActualHeight,RetryX=at.X,RetryY=at.Y,RetryHeight=retry.ActualHeight,Focused=retry.IsKeyboardFocused,AccessibleName=AutomationProperties.GetName(retry)});
   SaveWindowScreenshot(firstHost,Path.Combine(directory,"refresh-first-scan-cancelled.png"));
   firstInventory.Result.TrySetResult(new([],[],DateTimeOffset.UtcNow));firstInventory.Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
   retry.RaiseEvent(new(Button.ClickEvent));await Wait(()=>firstInventory.Calls==2);
   Check(firstVm.RefreshOperationActive&&firstHost.refreshContent is not null&&!firstVm.CanRetryScan,"actual Try again click starts a second inventory scan");
   firstInventory.Result.SetResult(new([row.Installed],[],DateTimeOffset.UtcNow));await firstVm.RefreshAsync();await Idle();
   Check(firstVm.TotalCount==1&&firstVm.LastCheckedAt is not null&&!retry.IsVisible&&firstVm.RefreshMessage=="Refresh complete","retry publishes a real result and clears cancellation state");
   SaveWindowScreenshot(firstHost,Path.Combine(directory,"refresh-first-scan-retried.png"));
  }
  finally{firstVm.StopDependencyChecks();firstHost.Close();}
  // Terminal refresh limitations use real coordinator/cache behavior with inert inputs.
  foreach(var mode in new[]{"failure","partial","offline","cache","paused","preflight"})
  {
   var inv=new RefreshProbeInventory();var dep=new RefreshProbeDependency();if(mode=="preflight")dep.Result.SetException(new IOException("Synthetic unavailable App Installer preflight"));else dep.Result.SetResult(new(mode=="paused",mode=="paused"?"Waiting for App Installer registration. Previous information is retained.":"Ready",[]));
   if(mode=="failure")inv.Result.SetException(new IOException("Synthetic unavailable inventory"));else inv.Result.SetResult(new([row.Installed],mode=="partial"?["Synthetic partial inventory; a source was unavailable."]:[],DateTimeOffset.UtcNow));
   var cachePath=Path.Combine(directory,"blocked-cache-file");if(mode=="cache")File.WriteAllText(cachePath,"Inert file blocks cache directory creation.");
   var limited=new MainWindowViewModel(new RefreshCoordinator(inv,new RefreshProbeResolver(row.Catalog),refreshCatalog:mode=="offline"?_=>Task.FromException(new IOException("Synthetic public catalog offline")):null),mode=="cache"?new SnapshotCache(cachePath):null,dependency:dep){UpdatesOnly=false};
   limited.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
   var priorChecked=limited.LastCheckedAt;var priorRow=limited.VisibleApps.Single();
   var host=new MainWindow(limited,null,null,CreateRefinementController(),presentationOnly:true);host.Show();await Idle();if(app.OwnerUiProfile=="minimum"){host.Width=780;host.Height=540;await Idle();}
   try
   {
    await limited.RefreshAsync();await Idle();Check(!limited.RefreshOperationActive&&host.refreshContent is null&&host.WarningText.IsVisible,mode+" closes refresh and retains accessible truthful limitation");
    if(mode=="preflight")Check(inv.Calls==0&&limited.LastCheckedAt==priorChecked&&ReferenceEquals(priorRow,limited.VisibleApps.Single())&&host.WarningText.Text.Contains("App Installer registration could not be checked")&&host.WarningText.Text.Contains("Refresh to try again"),"throwing preflight retains facts and visible retry attention after modal cleanup");
    if(mode=="paused")Check(inv.Calls==0&&limited.NativeReadsPaused,"paused registration performs zero inventory reads");
    if(mode=="cache")Check(limited.RefreshMessage.Contains("could not be saved"),"cache failure does not claim saved results");
    SaveWindowScreenshot(host,Path.Combine(directory,"refresh-terminal-"+mode+".png"));
   }
   finally{limited.StopDependencyChecks();host.Close();}
  }
  var retryInventory=new OutcomeInventory(row.Installed);var retryEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var retryVm=new MainWindowViewModel(new RefreshCoordinator(retryInventory,new OutcomeResolver(row.Catalog)),reconciliationDelay:async(_,ct)=>{retryEntered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);});
  retryVm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var retryHost=new MainWindow(retryVm,null,null,CreateRefinementController(),presentationOnly:true);retryHost.Show();await Idle();if(app.OwnerUiProfile=="minimum"){retryHost.Width=780;retryHost.Height=540;await Idle();}
  try
  {
   var completed=new AppUpdateResult(true,"Synthetic complete","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
   var retry=retryVm.RefreshAfterCompletedUpdatesAsync(new([new(row,BatchItemDisposition.Updated,completed.Message,completed)],1,false));await retryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));await Idle();
   Check(retryHost.refreshContent is not null&&retryVm.RefreshPhaseMessage=="Checking updated installations...","held retry gap retains actual phase and one owner");SaveWindowScreenshot(retryHost,Path.Combine(directory,"refresh-retry-cancel.png"));
   retryHost.refreshContent!.CancelButton.RaiseEvent(new(Button.ClickEvent));retryVm.CancelRefresh();await retry;await Idle();
   Check(retryInventory.Calls==1&&!retryVm.RefreshOperationActive&&retryHost.refreshContent is null&&retryVm.IsCompletionPending(row),"retry Cancel is idempotent and cannot schedule another scan or verify protected target");
  }
  finally{retryVm.StopDependencyChecks();retryHost.Close();}

  // Exact issued longer Off/absent + registration 1 summaries, both single and mixed, same batch.
  foreach(var state in new[]{FirefoxLauncherTelemetryState.Disabled,FirefoxLauncherTelemetryState.Absent})
  foreach(var mixed in new[]{false,true})
  {
   var review=OwnerOutcomeFixtures.VendorReview(state);var native=new AppUpdateReview(row,"Fixture",[],[],false,DateTimeOffset.UtcNow);
   var content=mixed?ModalContent.Batch(new([new(review.Row,review,null),new(row,native,null)],DateTimeOffset.UtcNow)):ModalContent.Update(review);
   var shown=ShowModalAsync(content);await Idle();var summary=Children(content).OfType<TextBlock>().Single(x=>x.Text==review.MaterialEffects!.Summary);
   var scroll=Children(content).OfType<ScrollViewer>().First();var actionY=content.CancelButton.TranslatePoint(new(0,0),this).Y;
   Check(scroll.ScrollableHeight<1&&summary.IsVisible&&actionY+content.CancelButton.ActualHeight<=ActualHeight,state+" registration 1 "+(mixed?"mixed":"single")+" exact issued summary and Yes/No fit without scrolling");
   SaveWindowScreenshot(this,Path.Combine(directory,"firefox-long-"+state.ToString().ToLowerInvariant()+"-"+(mixed?"mixed":"single")+".png"));CompleteModal(false);await shown;
  }
 }
}
