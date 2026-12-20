using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.App;
public partial class MainWindow:Window
{
 private readonly MainWindowViewModel viewModel;
#if UI_DIAGNOSTICS
 private readonly string? smokeDirectory;
 private readonly InstalledUpdateAcceptance? acceptance;
 private bool IsHarness => smokeDirectory is not null || acceptance is not null;
#else
 private bool IsHarness => false;
#endif
 private readonly bool presentationOnly;
 private readonly System.Windows.Threading.DispatcherTimer freshnessTimer=new(){Interval=TimeSpan.FromMinutes(1)};
 private bool projectingSelection;
 private object? projectedItemsSource;
 private System.Windows.Threading.DispatcherOperation? pendingSelectionProjection;
#if UI_DIAGNOSTICS
 public MainWindow(MainWindowViewModel vm,string? smokeDirectory=null):this(vm,smokeDirectory,null){}
 internal MainWindow(MainWindowViewModel vm,string? smokeDirectory,InstalledUpdateAcceptance? acceptance,Upracadabra.App.Updates.OwnUpdateController? updateController=null,bool presentationOnly=false,IAppUpdateBackend? appUpdateBackend=null)
#else
 internal MainWindow(MainWindowViewModel vm,Upracadabra.App.Updates.OwnUpdateController? updateController=null,bool presentationOnly=false,IAppUpdateBackend? appUpdateBackend=null)
#endif
 {
#if UI_DIAGNOSTICS
  this.smokeDirectory=smokeDirectory;
  this.acceptance=acceptance;
#endif
  var backend=appUpdateBackend??new PresentationOnlyUpdateBackend();appUpdates=new(backend);batchUpdates=new(backend);
  InitializeComponent();viewModel=vm;this.presentationOnly=presentationOnly;ownUpdates=updateController??CreateOwnUpdates();DataContext=vm;projectedItemsSource=ApplicationsGrid.ItemsSource;
  InitializeDependencyReconciliation();
  freshnessTimer.Tick+=(_,_)=>vm.ReevaluateFreshness();Activated+=(_,_)=>vm.ReevaluateFreshness();freshnessTimer.Start();
  SystemParameters.StaticPropertyChanged+=OnSystemAccessibilityChanged;
  magicPaused=!viewModel.Options.Animations;InitializeOwnUpdatePrompt();InitializeHeaderMagic();NativeWindowIdentity.Attach(this,IsHarness||presentationOnly);
  SourceInitialized+=(_,_)=>FitCurrentWorkArea();StateChanged+=(_,_)=>OnDetailsWindowStateChanged();
  vm.PropertyChanged+=(_,e)=>{
   UpdateRefreshPresentation();
   if(e.PropertyName==nameof(MainWindowViewModel.RefreshOperationActive)&&!vm.RefreshOperationActive)
    _=Dispatcher.InvokeAsync(OfferStoreSetup,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
   if(e.PropertyName is nameof(MainWindowViewModel.SelectedKey) or nameof(MainWindowViewModel.SelectedRow) or nameof(MainWindowViewModel.HasVisibleSelection))UpdateDetailsVisibility();else UpdateSummary();
   if(e.PropertyName==nameof(MainWindowViewModel.RefreshMessage))UIElementAutomationPeer.CreatePeerForElement(RefreshButton)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
   if(!viewModel.RefreshOperationActive&&e.PropertyName is nameof(MainWindowViewModel.VisibleApps) or nameof(MainWindowViewModel.SelectedKey)){pendingSelectionProjection?.Abort();var expectedKey=viewModel.SelectedKey;pendingSelectionProjection=Dispatcher.BeginInvoke(()=>{
    if(viewModel.RefreshOperationActive||viewModel.SelectedKey!=expectedKey)return;
    projectingSelection=true;try{ApplicationsGrid.SelectedItem=viewModel.VisibleApps.FirstOrDefault(row=>MainWindowViewModel.RowKey(row)==viewModel.SelectedKey);projectedItemsSource=ApplicationsGrid.ItemsSource;}finally{projectingSelection=false;}
    UpdateDetailsVisibility();
   });}
  };
  ModalLayer.SizeChanged+=(_,_)=>UpdateModalBounds();PreviewMouseDown+=OnPointerInput;PreviewKeyDown+=OnKeyDown;UpdateSummary();
 }
 private sealed class PresentationOnlyUpdateBackend:IAppUpdateBackend
 {
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>throw new InvalidOperationException("Native updates were not configured in application composition.");
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>throw new InvalidOperationException("Native updates were not configured in application composition.");
 }
 private async void OnLoaded(object sender,RoutedEventArgs e)
 {
  UpdatesToggle.Focus();
  if(presentationOnly)return;
#if UI_DIAGNOSTICS
  if(acceptance is not null){await RunInstalledAcceptanceAsync();return;}
  if(IsHarness){await RunSmokeAsync();return;}
#endif
  await viewModel.InitializeAsync();
 }
 private async void OnRefresh(object sender,RoutedEventArgs e)
 {if(desktopStoreCancellation is { } check){check.Cancel();return;}if(viewModel.IsUpdatingApp||viewModel.HasUpdateCommand)return;AppUpdateBanner.Visibility=Visibility.Collapsed;if(viewModel.RefreshOperationActive)viewModel.CancelRefresh();else await viewModel.RefreshAsync();}
 private async void OnClosing(object? sender,CancelEventArgs e)
 {
  if(viewModel.IsUpdatingApp&&!allowMonitorClose){e.Cancel=true;if(closePromptPending)return;closePromptPending=true;
   try{if(ModalActive)return;var prompt=new ModalContent("Close the update monitor?");prompt.Add("A running installer may continue. Upracadabra will keep monitoring its outcome in the background.");if(await ShowModalAsync(prompt)){DetachUpdateMonitor();if(batchUpdateActive||appUpdates.Progress.CanCancel)appUpdateCancellation?.Cancel();Close();}}
   finally{closePromptPending=false;}return;}
  StopDependencyReconciliation();CompleteModal(false);inlineMessageTimer.Stop();detailsCancellation?.Cancel();pendingSelectionProjection?.Abort();headerClosing=true;UpdateRefreshPresentation();SignalModalHost();SystemParameters.StaticPropertyChanged-=OnSystemAccessibilityChanged;freshnessTimer.Stop();viewModel.CancelRefresh();CloseOwnUpdates();StopHeaderMagic();StopRefreshRotation();
 }
 private void OnSystemAccessibilityChanged(object? sender,PropertyChangedEventArgs e)=>Dispatcher.Invoke(UpdateSummary);
 private void UpdateSummary()
 {
  if(viewModel is null)return;var app=(App)Application.Current;
   viewModel.SetOwnUpdateBusy(ownUpdates.BlocksOtherUpdates);
  NativeConstellation.Visibility=app.IsHighContrast?Visibility.Collapsed:Visibility.Visible;
  ApprovedHeaderArtwork.Visibility=NativeConstellation.Visibility;
  NativeWordmark.Visibility=app.IsHighContrast?Visibility.Visible:Visibility.Collapsed;
  var checking=desktopStoreCancellation is not null;
  RefreshButton.IsEnabled=checking||!viewModel.IsUpdatingApp&&!viewModel.HasUpdateCommand&&!viewModel.RefreshOperationActive;
  RefreshLabel.Text=checking?"Cancel":"Check now";
  RefreshButton.ToolTip=checking?"Cancel Store check (Esc)":"Check for updates (F5)";
  AutomationProperties.SetName(RefreshButton,checking?"Cancel Store check":"Check for updates");
  AutomationProperties.SetHelpText(RefreshButton,(string)RefreshButton.ToolTip);
  UpdateHeaderMagic();UpdateRefreshRotation();UpdateRefreshPresentation();
  var ready=viewModel.AutomaticUpdateCount;
  UpdateAllButton.Content=$"Update {ready} apps";
  AutomationProperties.SetName(UpdateAllButton,$"Review {ready} automatic updates");
  UpdateAllButton.Visibility=ready>=2?Visibility.Visible:Visibility.Collapsed;
  UpdateAllButton.IsEnabled=ready>=2&&viewModel.AreUpdateActionsEnabled&&!ownUpdates.BlocksOtherUpdates;
  UpdateAllButton.ToolTip=$"Review all {ready} automatic updates, including apps outside this view.";
  DesktopStoreButton.IsEnabled=viewModel.AreUpdateActionsEnabled;
  if(viewModel.RefreshOperationActive)return;
  var warnings=viewModel.MainWarnings.ToList();
  if(viewModel.RefreshMessage.StartsWith("Refresh could not",StringComparison.Ordinal))warnings.Add(viewModel.RefreshMessage);
  WarningText.Text=string.Join("  ",warnings);WarningText.Visibility=warnings.Count==0?Visibility.Collapsed:Visibility.Visible;
  EmptyState.Visibility=viewModel.VisibleApps.Count==0?Visibility.Visible:Visibility.Collapsed;
  RetryScanButton.Visibility=viewModel.CanRetryScan?Visibility.Visible:Visibility.Collapsed;
  ClearSearchButton.Visibility=viewModel.CanClearSearch?Visibility.Visible:Visibility.Collapsed;
  FooterText.Text=checking?"Checking Microsoft Store…":viewModel.ShowRefreshCancelledNotice?MainWindowViewModel.RefreshCancelledMessage:
   viewModel.LastCheckedAt is { } date?"Last checked "+date.ToLocalTime().ToString(date.LocalDateTime.Date==DateTime.Today?"t":"g"):"";
  FooterText.ToolTip=viewModel.InventorySummary;
  UpdateDetailsVisibility();
 }
 private void OnSortMenu(object sender,RoutedEventArgs e)
 {
  var menu=ApplicationsGrid.ContextMenu;
  menu.PlacementTarget=(Button)sender;
  menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Top;
  menu.IsOpen=true;
 }
 private void OnSortList(object sender,RoutedEventArgs e)=>SortList(sender,false);
 private void OnSeparateRecords(object sender,RoutedEventArgs e)
 {
  viewModel.ShowSeparateRecords=((MenuItem)sender).IsChecked;
  viewModel.AllApps=true;
 }
 private void OnSortListReverse(object sender,RoutedEventArgs e)=>SortList(sender,true);
 private void SortList(object sender,bool descending)
 {
  if(sender is MenuItem {Tag:string key}&&Enum.TryParse<AppSortColumn>(key,out var sort))viewModel.SetSort(sort,descending);
 }
 private void OnRowPointerDown(object sender,MouseButtonEventArgs e)
 {
  for(var node=e.OriginalSource as DependencyObject;node is not null;node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node))
   if(node is DataGridRow row&&row.Item is AppRow){ApplicationsGrid.SelectedItem=row.Item;break;}
  // Preserve normal button/link input and keyboard focus behavior.
 }
 private void OnSelectionChanged(object sender,SelectionChangedEventArgs e)
 {if(projectingSelection||viewModel.RefreshOperationActive)return;if(!retainResults&&!viewModel.IsUpdatingApp&&!viewModel.IsRefreshing&&ReferenceEquals(projectedItemsSource,ApplicationsGrid.ItemsSource))AppUpdateBanner.Visibility=Visibility.Collapsed;if(ApplicationsGrid.SelectedItem is AppRow row)viewModel.SelectedKey=MainWindowViewModel.RowKey(row);else if(ReferenceEquals(projectedItemsSource,ApplicationsGrid.ItemsSource))viewModel.SelectedKey=null;UpdateDetailsVisibility();}
 private async void OnRetryScan(object sender,RoutedEventArgs e){if(viewModel.CanRetryScan)await viewModel.RefreshAsync();}
 private void OnClearSearch(object sender,RoutedEventArgs e){viewModel.SearchText="";SearchBox.Focus();}
 private void OnProductPage(object sender,RoutedEventArgs e)
 {if((sender as Button)?.DataContext is AppRow row&&viewModel.TryGetProductPageUri(MainWindowViewModel.RowKey(row),out var uri))OpenUri(uri!);}
 private void OnDownload(object sender,RoutedEventArgs e)
 {
  if((sender as Button)?.DataContext is not AppRow row)return;
  if((sender as Button)?.Tag is "creative-cloud")
  {
   if(IsHarness||presentationOnly||headerClosing)return;
   if(viewModel.CanOpenCreativeCloud(row) && !Platform.Windows.AppUpdates.CreativeCloudLauncher.TryOpen())
    OpenUri(Core.Providers.AdobeReleases.Instructions);
   return;
  }
  if((sender as Button)?.Tag is "store")
  {
   if(viewModel.CanOpenStoreOffer(row))OpenStoreUpdates();
   return;
  }
  if(viewModel.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out var uri))OpenUri(uri!);
 }
 private CancellationTokenSource? desktopStoreCancellation;
 private bool checkingDesktop;
 private async void OfferStoreSetup()
 {
  if(IsHarness||presentationOnly||headerClosing||ModalActive||updateModalSessionDepth>0)return;
  if(viewModel.TakeStoreInvitation())await ConfigureStoreAsync();
 }
 private async void OnSettings(object sender,RoutedEventArgs e)
 {
  if(ModalActive||headerClosing||viewModel.RefreshOperationActive)return;
  var options=viewModel.Options;
  var settings=new ModalContent("Settings","Save","Cancel"){PreferredWidth=448};
  CheckBox Switch(string label,bool value)
  {
   var toggle=new CheckBox{Content=label,FontSize=15,IsChecked=value,Margin=new(0,7,0,10)};
   toggle.SetResourceReference(StyleProperty,"SettingsSwitch");
   AutomationProperties.SetName(toggle,label);
   settings.Body.Children.Add(toggle);
   return toggle;
  }
  var startup=Switch("Check for updates at startup",options.AtStartup);
  var store=Switch("Check the Microsoft Store",options.CheckStore);
  var publishers=Switch("Check publishers for updates",options.CheckPublishers);
  publishers.ToolTip="Compare releases from app developers, including Adobe, Microsoft and GitHub projects. WinGet stays on.";
  var motion=Switch("Play animations",options.Animations);
  motion.ToolTip="Animate the header and progress indicators. Progress text and percentages always update.";
  if(!AllowsMotion){motion.IsEnabled=false;motion.ToolTip="Windows has animations turned off.";}
  AutomationProperties.SetHelpText(motion,(string)motion.ToolTip);
  if(!await ShowModalAsync(settings)||headerClosing)return;
  try
  {
   var next=options with{CheckStore=store.IsChecked==true,CheckPublishers=publishers.IsChecked==true,
       AtStartup=startup.IsChecked==true,Animations=motion.IsChecked==true};
   magicPaused=!next.Animations;
   await viewModel.SaveOptionsAsync(next);
  }
  catch(Exception){await ShowErrorAsync("Couldn’t save settings. Check your preferences and try again.");}
  finally{magicPaused=!viewModel.Options.Animations;if(!headerClosing)UpdateSummary();}
 }
 private async void OnScanDetails(object sender,RoutedEventArgs e)
 {
  if(ModalActive||headerClosing||viewModel.RefreshOperationActive)return;
  var details=new ModalContent("Scan details",no:"Done",confirmation:false){PreferredWidth=480};
  details.Add(viewModel.InventorySummary);
  if(viewModel.LastTimings is { } times)
  {
   var retained=viewModel.RegistrationCount-times.Installations;
   var grouped=viewModel.RegistrationCount-viewModel.TotalCount;
   details.Add($"{times.SourceRecords} source records  ·  {times.Installations} registrations"
       +(grouped>0?$"  ·  {grouped} grouped with apps":"")
       +(retained>0?$"  ·  {retained} kept from the previous scan":""),13,true,6);
   var stages=new List<string>{ $"Inventory {times.Inventory.TotalSeconds:0.0}s", $"Sources {times.Source.TotalSeconds:0.0}s",
    $"Comparison {times.Comparison.TotalSeconds:0.0}s" };
   if(times.StoreWait.TotalSeconds>=.05)stages.Add($"Store wait {times.StoreWait.TotalSeconds:0.0}s");
   if(times.Desktop.TotalSeconds>=.05)stages.Add($"Store desktop {times.Desktop.TotalSeconds:0.0}s");
   if(times.Revalidation.TotalSeconds>=.05)stages.Add($"Version check {times.Revalidation.TotalSeconds:0.0}s");
   details.Add(string.Join("  ·  ",stages),13,true,6);
  }
  if(viewModel.UnresolvedCount>0)details.Add($"Couldn’t verify {viewModel.UnresolvedCount} of {viewModel.TotalCount} apps.",14,true);
  if(viewModel.CoverageSummary.Length>0)details.Add(viewModel.CoverageSummary,14,false,10);
  if(viewModel.StoreLimits.Length>0)details.Add(viewModel.StoreLimits,13,true,6);
  foreach(var notice in viewModel.MainWarnings)details.Add(notice,13,true,6);
  await ShowModalAsync(details);
 }
 private async Task ConfigureStoreAsync()
 {
  if(IsHarness||presentationOnly||headerClosing||ModalActive||desktopStoreCancellation is not null)return;
  using var cancellation=new CancellationTokenSource();
  ModalContent? error=null;
  var declined=false;
  try
  {
   desktopStoreCancellation=cancellation;
   await viewModel.ConfigureDesktopStoreAsync(async (terms,_)=>
   {
    if(terms is null||!viewModel.Options.CheckStore)return false;
    var review=ModalContent.DesktopStoreReview(terms,OpenUri);
    var accepted=await ShowModalAsync(review,cancellation.Token);
    if(headerClosing||cancellation.IsCancellationRequested)return false;
    declined=!accepted;
    if(accepted){checkingDesktop=true;UpdateHeaderMagic();UpdateRefreshPresentation();}
    return accepted;
   },cancellation.Token);
   if(declined&&!headerClosing)await viewModel.SaveOptionsAsync(viewModel.Options with { CheckStore=false });
  }
  catch(OperationCanceledException) { }
  catch(InvalidDataException){error=ModalContent.Error("The Store agreement changed or can’t be verified. Desktop checks remain off. Review the terms again or use Microsoft Store.");}
  catch(TimeoutException){error=ModalContent.Error("Microsoft Store didn’t respond in time. Try again later.");}
  catch(Exception ex){error=ModalContent.Error("Couldn’t change desktop Store checks. Check the setting and try again.",$"0x{ex.HResult:X8}");}
  finally{checkingDesktop=false;desktopStoreCancellation=null;if(!headerClosing)UpdateSummary();}
  if(error is not null&&!headerClosing)await ShowModalAsync(error);
 }
 private void OpenStoreUpdates()
 {
  if(IsHarness||presentationOnly||!viewModel.AreUpdateActionsEnabled)return;
  // Only this fixed OS destination is permitted. Never launch a protocol supplied by metadata.
  try{Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates"){UseShellExecute=true});}
  catch(Exception error){_=ShowErrorAsync("Microsoft Store could not be opened.",error.Message);}
 }
 private void OpenUri(Uri uri)
 {if(IsHarness||presentationOnly)return;if(!OfficialPagePolicy.IsPageUri(uri))return;try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}catch(Exception error){_=ShowErrorAsync("The link could not be opened.",error.ToString());}}
 private async void OnAbout(object sender,RoutedEventArgs e)=>await ShowAboutAsync();
 private void OnKeyDown(object sender,KeyEventArgs e)
 {FocusCue.SetKeyboardMode(this,true);if(HandleRefreshKey(e)||HandleModalKey(e))return;if(e.Key==Key.F5){e.Handled=true;if(!viewModel.RefreshOperationActive&&!viewModel.IsRefreshing&&!viewModel.IsUpdatingApp){AppUpdateBanner.Visibility=Visibility.Collapsed;_=viewModel.RefreshAsync();}}else if(e.Key==Key.Escape&&viewModel.IsRefreshing){e.Handled=true;viewModel.CancelRefresh();}else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;SearchBox.Focus();SearchBox.SelectAll();}else if(e.SystemKey==Key.A&&Keyboard.Modifiers==ModifierKeys.Alt){e.Handled=true;OnAbout(this,new());}}
 private void OnPointerInput(object sender,MouseButtonEventArgs e)=>FocusCue.SetKeyboardMode(this,false);
}
