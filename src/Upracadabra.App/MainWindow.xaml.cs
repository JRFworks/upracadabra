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
  ((App)Application.Current).SetAppearance(vm.Options.DarkMode);
  StateChanged += (_, _) => UpdateWindowControls();
  Desk.SizeChanged += (_, _) => PositionUpdateHost();
  vm.ReviewStoreTerms = ReviewStoreTermsAsync;
  InitializeDependencyReconciliation();
  freshnessTimer.Tick+=(_,_)=>vm.ReevaluateFreshness();Activated+=(_,_)=>vm.ReevaluateFreshness();freshnessTimer.Start();
  SystemParameters.StaticPropertyChanged+=OnSystemAccessibilityChanged;
  magicPaused=!viewModel.Options.Animations;InitializeOwnUpdatePrompt();InitializeHeaderMagic();NativeWindowIdentity.Attach(this,IsHarness||presentationOnly);
  SourceInitialized+=(_,_)=>FitCurrentWorkArea();
  vm.PropertyChanged+=(_,e)=>{
   if(e.PropertyName==nameof(MainWindowViewModel.Options))
   {
    magicPaused=!viewModel.Options.Animations;
    ((App)Application.Current).SetAppearance(viewModel.Options.DarkMode);
   }
   UpdateRefreshPresentation();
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
  await ShowStartupResultAsync();
 }
 private async Task ShowStartupResultAsync()
 {
  if(headerClosing || ModalActive || !viewModel.OpenStartupInventory()) return;
  RefreshButton.Focus();
  var limited = viewModel.StartupCoverageLimited;
  var summary = new ModalContent(limited ? "No updates confirmed" : "No updates found", confirmation: false)
  {
   PreferredWidth = 420
  };
  var unresolved = viewModel.UnresolvedCount;
  var compared = viewModel.TotalCount - unresolved;
  if (unresolved == 0)
   summary.Add(limited ? "Some checks were unavailable. See Scan details." : $"Checked {Apps(compared)}.");
  else if (compared == 0)
   summary.Add("We couldn’t compare any versions. See Scan details.");
  else
   summary.Add($"Compared versions for {compared} of {Apps(viewModel.TotalCount)}. See Scan details for the rest.");
  await ShowModalAsync(summary);
 }
 private async void OnRefresh(object sender,RoutedEventArgs e)
 {if(viewModel.IsUpdatingApp||viewModel.HasUpdateCommand)return;AppUpdateBanner.Visibility=Visibility.Collapsed;if(viewModel.RefreshOperationActive)viewModel.CancelRefresh();else await viewModel.RefreshAsync();}
 private async void OnClosing(object? sender,CancelEventArgs e)
 {
  if(viewModel.IsUpdatingApp&&!allowMonitorClose){e.Cancel=true;if(closePromptPending)return;closePromptPending=true;
   try{if(ModalActive)return;var prompt=new ModalContent("Close the update monitor?");prompt.Add("A running installer may continue. Upracadabra will keep monitoring its outcome in the background.");if(await ShowModalAsync(prompt)){DetachUpdateMonitor();if(batchUpdateActive||appUpdates.Progress.CanCancel)appUpdateCancellation?.Cancel();Close();}}
   finally{closePromptPending=false;}return;}
  StopDependencyReconciliation();CompleteModal(false);inlineMessageTimer.Stop();pendingSelectionProjection?.Abort();headerClosing=true;UpdateRefreshPresentation();SignalModalHost();SystemParameters.StaticPropertyChanged-=OnSystemAccessibilityChanged;freshnessTimer.Stop();viewModel.CancelRefresh();CloseOwnUpdates();StopHeaderMagic();StopRefreshRotation();
 }
 private void OnSystemAccessibilityChanged(object? sender,PropertyChangedEventArgs e)=>Dispatcher.Invoke(UpdateSummary);
 private void UpdateSummary()
 {
  if(viewModel is null)return;var app=(App)Application.Current;
   viewModel.SetOwnUpdateBusy(ownUpdates.BlocksOtherUpdates);
  NativeConstellation.Visibility=app.IsHighContrast?Visibility.Collapsed:Visibility.Visible;
  ApprovedHeaderArtwork.Visibility=NativeConstellation.Visibility;
  NativeWordmark.Visibility=app.IsHighContrast?Visibility.Visible:Visibility.Collapsed;
  RefreshButton.IsEnabled=!viewModel.IsUpdatingApp&&!viewModel.HasUpdateCommand&&!viewModel.RefreshOperationActive&&!ownUpdates.BlocksOtherUpdates;
  RefreshLabel.Text="Check now";
  RefreshButton.ToolTip="Check for updates (F5)";
  AutomationProperties.SetName(RefreshButton,"Check for updates");
  AutomationProperties.SetHelpText(RefreshButton,(string)RefreshButton.ToolTip);
  UpdateHeaderMagic();UpdateRefreshRotation();UpdateRefreshPresentation();
  SettingsButton.IsEnabled=viewModel.AreUpdateActionsEnabled;
  if(viewModel.RefreshOperationActive)return;
  UpdateListHeading();
  StatusColumn.Visibility=viewModel.ShowingSavedList?Visibility.Collapsed:Visibility.Visible;
  var warnings=viewModel.MainWarnings.ToList();
  if(viewModel.RefreshMessage.StartsWith("Refresh could not",StringComparison.Ordinal))warnings.Add(viewModel.RefreshMessage);
  WarningText.Text=string.Join("  ",warnings);WarningText.Visibility=warnings.Count==0?Visibility.Collapsed:Visibility.Visible;
  EmptyState.Visibility=viewModel.VisibleApps.Count==0?Visibility.Visible:Visibility.Collapsed;
  RetryScanButton.Visibility=viewModel.CanRetryScan?Visibility.Visible:Visibility.Collapsed;
  ClearSearchButton.Visibility=viewModel.CanClearSearch?Visibility.Visible:Visibility.Collapsed;
  FooterText.Text=viewModel.ShowRefreshCancelledNotice?MainWindowViewModel.RefreshCancelledMessage:
   viewModel.LastCheckedAt is { } date?(viewModel.ShowingSavedList?"Saved list · ":"Checked at ")+date.ToLocalTime().ToString(date.LocalDateTime.Date==DateTime.Today?"t":"g"):"";
  CheckedMark.Visibility=viewModel.LastCheckedAt is not null && !viewModel.ShowingSavedList && !viewModel.ShowRefreshCancelledNotice
   && !viewModel.PartialStoreScan ? Visibility.Visible : Visibility.Collapsed;
  FooterText.ToolTip=viewModel.InventorySummary;
  var partialStore=viewModel.PartialStoreScan;
  ScanDetailsButton.Content=partialStore?"Scan details (partial)":"Scan details";
  ScanDetailsButton.ToolTip=partialStore?"Some Store checks didn’t finish. Select Check now to try again.":null;
  ScanDetailsButton.SetResourceReference(ForegroundProperty,partialStore?"Concern":"Gold");
  UpdateDetailsVisibility();
 }
 private void OnSortMenu(object sender,RoutedEventArgs e)
 {
  var menu=ApplicationsGrid.ContextMenu;
  menu.PlacementTarget=(Button)sender;
  menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Top;
  menu.IsOpen=true;
 }
 private void OnSortOpened(object sender, RoutedEventArgs e)
 {
  var menu=(ContextMenu)sender;
  foreach (var item in menu.Items.OfType<MenuItem>())
  {
   item.Visibility=viewModel.ShowingSavedList && item.Tag is "Status" or "AvailableVersion" ? Visibility.Collapsed : Visibility.Visible;
   item.IsChecked = item.Tag is string key && Enum.TryParse<AppSortColumn>(key, out var sort)
    && viewModel.IsSortedBy(sort, item.CommandParameter is "Descending");
  }
 }
 private void OnSortList(object sender,RoutedEventArgs e)
 {
  if(sender is MenuItem { Tag: string key } item && Enum.TryParse<AppSortColumn>(key,out var sort))
   viewModel.SetSort(sort, item.CommandParameter is "Descending");
 }
 private void OnRowPointerDown(object sender,MouseButtonEventArgs e)
 {
  for(var node=e.OriginalSource as DependencyObject;node is not null;node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node))
  {
   if (node is CheckBox or Button) return;
   if (node is DataGridRow row && row.Item is AppRow)
   {
    if (!ModalActive && !viewModel.IsUpdatingApp) panelClosed = showPlan = false;
    ApplicationsGrid.SelectedItem = row.Item;
    UpdateDetailsVisibility();
    break;
   }
  }
  // Preserve normal button/link input and keyboard focus behavior.
 }
 private void OnSelectionChanged(object sender,SelectionChangedEventArgs e)
 {if(projectingSelection||viewModel.RefreshOperationActive)return;if(!retainResults&&!viewModel.IsUpdatingApp&&!viewModel.IsRefreshing&&ReferenceEquals(projectedItemsSource,ApplicationsGrid.ItemsSource))AppUpdateBanner.Visibility=Visibility.Collapsed;if(ApplicationsGrid.SelectedItem is AppRow row)
  {
   if (ApplicationsGrid.IsKeyboardFocusWithin && !viewModel.IsUpdatingApp && !ModalActive) showPlan = false;
   viewModel.SelectedKey=MainWindowViewModel.RowKey(row);
  }else if(ReferenceEquals(projectedItemsSource,ApplicationsGrid.ItemsSource))viewModel.SelectedKey=null;UpdateDetailsVisibility();}
 private async void OnRetryScan(object sender,RoutedEventArgs e){if(viewModel.CanRetryScan)await viewModel.RefreshAsync();}
 private void OnClearSearch(object sender,RoutedEventArgs e){viewModel.SearchText="";SearchBox.Focus();}
 private void OnDownload(object sender,RoutedEventArgs e)
 {
  if ((sender as Button)?.DataContext is not AppRow row || ModalActive || headerClosing || IsHarness || presentationOnly) return;
  var action = AppDetailsAction.For(row, DateTimeOffset.UtcNow);
  if (viewModel.CanUseDetailsAction(row, action)) OpenExternal(action);
 }
 private void OpenExternal(AppDetailsAction action)
 {
  if (IsHarness || presentationOnly || headerClosing) return;
  switch (action.Route)
  {
   case DetailRoute.CreativeCloud:
    if (!Platform.Windows.AppUpdates.CreativeCloudLauncher.TryOpen()) OpenUri(Core.Providers.AdobeReleases.Instructions);
    break;
   case DetailRoute.Store: OpenStoreUpdates(); break;
   case DetailRoute.WindowsUpdate:
    // Open the settings page only. The action URI would start a system check.
    try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); }
    catch (Exception) { _ = ShowErrorAsync("Open Windows Settings and choose Windows Update."); }
    break;
   case DetailRoute.Page when action.Page is { } page: OpenUri(page); break;
  }
 }
 private async void OnSettings(object sender,RoutedEventArgs e)
 {
  if(ModalActive||headerClosing||viewModel.RefreshOperationActive)return;
  await ShowModalAsync(ModalContent.Settings(viewModel, AllowsMotion));
 }
 private void OnModalBackdrop(object sender, MouseButtonEventArgs e)
 {
  if(e.OriginalSource != ModalLayer || currentModal?.DismissOnBackdrop != true)return;
  e.Handled=true;
  CompleteModal(false);
 }
 private async void OnScanDetails(object sender, RoutedEventArgs e)
 {
  if (ModalActive || headerClosing || viewModel.RefreshOperationActive) return;
  var details = new ModalContent("Scan details", confirmation: false) { PreferredWidth = 500 };
  // Build the clipboard summary from the same labels as the dialog,
  // including collapsed timings. Do not include the inventory or debug log.
  var report = new List<string> { details.Heading };
  void Summary(string message, double size = 14, bool muted = false, double top = 0)
  {
   report.Add(message);
   details.Add(message, size, muted, top);
  }
  Summary(viewModel.InventorySummary);
  if (viewModel.ShowingSavedList)
  {
   if (viewModel.RegistrationCount > viewModel.TotalCount)
    Summary($"{viewModel.RegistrationCount} registrations  ·  {viewModel.RegistrationCount - viewModel.TotalCount} grouped with apps", 13, true);
   Summary("Select Check now to check for updates.", 14, true, 6);
  }
  else if (viewModel.LastCheckedAt is not null)
  {
   var missing = viewModel.UnresolvedCount;
   if (missing > 0)
   {
    Summary($"Couldn’t compare versions for {missing} " + (missing == 1 ? "app" : "apps"), 15, false, 9);
    var breakdown = new StackPanel();
    foreach (var (label, count) in viewModel.UnresolvedReasons)
     breakdown.Children.Add(Line(label, count.ToString()));
    var box = new Border { Child = breakdown, CornerRadius = new(10), Padding = new(14, 8, 14, 8), Margin = new(0, 2, 0, 8) };
    box.SetResourceReference(BackgroundProperty, "Surface");
    details.Body.Children.Add(box);
   }
   if (viewModel.StoreLimits.Length > 0) Summary(viewModel.StoreLimits, 14, false, 6);
   if (viewModel.CoverageSummary.Length > 0)
    Summary("Store matches  ·  " + viewModel.CoverageSummary, 13, true);
   if (viewModel.LastTimings is { } times)
   {
    var stages = new StackPanel();
    var total = times.Inventory + times.Source + times.Comparison + times.StoreWait + times.Desktop + times.Revalidation;
    var timingLabel = $"Scan time  ·  {total.TotalSeconds:0.0} s";
    report.Add(timingLabel);
    void Duration(string label, TimeSpan duration)
    {
     if (duration.TotalSeconds >= .05) stages.Children.Add(Line(label, $"{duration.TotalSeconds:0.0} s"));
    }
    Duration("Reading installed apps", times.Inventory);
    Duration("Checking sources", times.Source);
    Duration("Comparing versions", times.Comparison);
    Duration("Waiting for Store list", times.StoreListWait);
    Duration("Waiting for Store apps", times.StoreAppWait);
    Duration("Store desktop checks", times.Desktop);
    Duration("Confirming versions", times.Revalidation);
    var retained = viewModel.RegistrationCount - times.Installations;
    var grouped = viewModel.RegistrationCount - viewModel.TotalCount;
    stages.Children.Add(Line("Source records", times.SourceRecords.ToString()));
    stages.Children.Add(Line("Registrations", times.Installations.ToString()));
    if (retained > 0) stages.Children.Add(Line("Kept from last scan", retained.ToString()));
    if (grouped > 0) stages.Children.Add(Line("Grouped with apps", grouped.ToString()));
    var timing = new Expander { Header = timingLabel, FontSize = 14,
        Content = stages, Margin = new(0, 8, 0, 0) };
    timing.SetResourceReference(StyleProperty, "DetailToggle");
    details.Body.Children.Add(timing);
   }
  }
  var warnings = viewModel.MainWarnings;
  foreach (var notice in warnings) details.Add(notice, 13, true, 6);
  // Provider warnings can contain identifiers or paths. Keep the clipboard
  // report aggregate even when the dialog has a detailed warning.
  if (warnings.Count > 0) report.Add($"Additional warnings  {warnings.Count}");
  details.AddHeadingCopy("Copy scan details to clipboard", () => string.Join(Environment.NewLine, report));
  await ShowModalAsync(details);

  DockPanel Line(string label, string value)
  {
   report.Add($"{label}  {value}");
   var line = new DockPanel { Margin = new(0, 3, 0, 3) };
   var count = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new(12, 0, 0, 0) };
   DockPanel.SetDock(count, Dock.Right);
   line.Children.Add(count);
   var text = new TextBlock { Text = label, FontSize = 14, TextWrapping = TextWrapping.Wrap };
   text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
   line.Children.Add(text);
   AutomationProperties.SetName(line, $"{label} {value}");
   return line;
  }
 }
 private bool reviewingStore;
 private async Task<bool> ReviewStoreTermsAsync(Core.Store.DesktopStoreTerms terms, CancellationToken token)
 {
  token.ThrowIfCancellationRequested();
  if (headerClosing || presentationOnly || IsHarness) throw new InvalidOperationException("Review unavailable.");
  // Temporarily give the scan's modal host to the agreement. No inventory
  // or source requests can start while this decision is pending.
  reviewingStore = true;
  try
  {
   if (refreshContent is { } progress)
   {
    progress.Stop();
    refreshContent = null;
    if (ReferenceEquals(ModalPresenter.Content, progress)) ModalPresenter.Content = null;
    SignalModalHost();
   }
   var review = ModalContent.DesktopStoreReview(terms, OpenUri);
   var declined = false;
   review.CancelButton.Click += (_, _) => declined = true;
   var accepted = await ShowModalAsync(review, token);
   if (!accepted && !declined) viewModel.CancelRefresh();
   token.ThrowIfCancellationRequested();
   return accepted;
  }
  finally
  {
   reviewingStore = false;
   if (!headerClosing) UpdateRefreshPresentation();
  }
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
 {FocusCue.SetKeyboardMode(this,true);if(HandleRefreshKey(e)||HandleModalKey(e))return;if(e.Key==Key.F5){e.Handled=true;if(!viewModel.RefreshOperationActive&&!viewModel.IsRefreshing&&!viewModel.IsUpdatingApp){AppUpdateBanner.Visibility=Visibility.Collapsed;_=viewModel.RefreshAsync();}}else if(e.Key==Key.Escape&&viewModel.IsRefreshing){e.Handled=true;viewModel.CancelRefresh();}else if(e.Key==Key.Escape&&viewModel.CanClearSearch&&SearchBox.IsKeyboardFocusWithin){e.Handled=true;OnClearSearch(this,new());}else if(e.Key==Key.Escape&&Inspector.IsVisible){e.Handled=true;OnClosePanel(this,new());}else if(e.Key is Key.F or Key.K&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;SearchBox.Focus();SearchBox.SelectAll();}else if(e.SystemKey==Key.A&&Keyboard.Modifiers==ModifierKeys.Alt){e.Handled=true;OnAbout(this,new());}}
 private void OnPointerInput(object sender,MouseButtonEventArgs e)=>FocusCue.SetKeyboardMode(this,false);
}
