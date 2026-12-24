using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
 private Rect CurrentWorkArea()
 {
  var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};if(!GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(this).Handle,2),ref info))return SystemParameters.WorkArea;
  var transform=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;var first=transform?.Transform(new Point(info.Work.Left,info.Work.Top))??new Point(info.Work.Left,info.Work.Top);var last=transform?.Transform(new Point(info.Work.Right,info.Work.Bottom))??new Point(info.Work.Right,info.Work.Bottom);return new Rect(first,last);
 }
 private void FitCurrentWorkArea(){var area=CurrentWorkArea();MinWidth=Math.Min(MinWidth,Math.Max(320,area.Width-16));MinHeight=Math.Min(MinHeight,Math.Max(240,area.Height-16));Width=Math.Min(1040,area.Width-16);Height=Math.Min(624,area.Height-16);if(!double.IsNaN(Left))Left=Math.Clamp(Left,area.Left+8,Math.Max(area.Left+8,area.Right-Width-8));if(!double.IsNaN(Top))Top=Math.Clamp(Top,area.Top+8,Math.Max(area.Top+8,area.Bottom-Height-8));}

 private bool Wide => ParentSurface.ActualWidth >= 990;
 private bool CanDock => Wide && Desk.ActualHeight >= 340;

 private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
 {
  var size = e.NewSize;
  // Keep the inventory, actions and inspector within one readable span.
  // The window background and caption buttons still reach the screen edges.
  const double maximumWorkspace = 1600;
  var gutter = Math.Max(Math.Max(12, Math.Round((size.Width - 1040) * .055 + 20)),
      (size.Width - maximumWorkspace) / 2);
  var space = Math.Clamp((size.Height - 624) / 276, 0, 1);
  Workspace.Margin = new(gutter, 0, gutter, 10 + Math.Round(space * 10));
  HeaderRow.Margin = new(gutter, 0, Math.Max(155, gutter), 0);
  Masthead.Height = new(52 + Math.Round(16 * space));
  Wordmark.Height = size.Width < 660 ? 27 : 40 + Math.Round(14 * space);
  Wordmark.Margin = new(0, 0, size.Width < 700 ? 7 : 28, 0);
  Wordmark.Visibility = size.Width < 560 ? Visibility.Collapsed : Visibility.Visible;
  ModalLayer.Margin = new(0, Masthead.Height.Value, 0, 0);
  Resources["InventoryRowHeight"] = 49 + Math.Round(11 * space);
  Resources["SectionHeight"] = 32 + Math.Round(11 * space);
  BatchBar.Padding = new(9, 5 + Math.Round(space * 4), 13, 5 + Math.Round(space * 4));
  UpdateAllButton.MinHeight = 31 + Math.Round(space * 4);
  ColumnTitles.Height = 33 + Math.Round(space * 9);
  WindowControls.Margin = new(0, (Masthead.Height.Value - 34) / 2, 4, 0);
  Toolbar.Margin = new(0, 10 + space * 10, 0, 12 + space * 11);
  var workspaceWidth = size.Width - gutter * 2;
  PageHeading.MaxWidth = workspaceWidth < 742 ? Math.Max(0, workspaceWidth) : Math.Max(260, workspaceWidth - 525);
  HeadingText.FontSize = 23 + Math.Round(7 * space);
  PanelTabs.Height = 38 + Math.Round(9 * space);
  UpdateDetailsVisibility();
  PositionUpdateHost();
 }

 private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
 {
  var stack = e.NewSize.Width < 742;
  Grid.SetColumnSpan(PageHeading, stack ? 3 : 1);
  Grid.SetColumn(SearchArea, stack ? 0 : 1);
  Grid.SetColumnSpan(SearchArea, stack ? 2 : 1);
  Grid.SetRow(SearchArea, stack ? 1 : 0);
  Grid.SetRow(ScanActions, stack ? 1 : 0);
  SearchArea.Margin = stack ? new(0, 7, 8, 0) : new(14, 0, 10, 0);
  SearchField.MaxWidth = stack ? double.PositiveInfinity : 310;
  ScanActions.Margin = stack ? new(0, 7, 0, 0) : new();
  if (stack) PageHeading.MaxWidth = e.NewSize.Width;
  FilterLabel.Visibility = e.NewSize.Width < 520 ? Visibility.Collapsed : Visibility.Visible;
  RefreshLabel.Visibility = e.NewSize.Width < 440 ? Visibility.Collapsed : Visibility.Visible;
  UpdateSearchShortcut();
 }

 private void OnListFrameResized(object sender, SizeChangedEventArgs e)
 {
  ListFrame.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), 12, 12);
 }

 private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
 {
  var width = e.NewSize.Width;
  // Keep the headings operable down to the minimum window width.
  var columns = width >= 550;
  Resources["NameColumnShare"] = new GridLength(width < 680 ? 8 : 10, GridUnitType.Star);
  Resources["VersionFontSize"] = width < 680 ? 13d : 14d;
  ApplicationsGrid.HeadersVisibility = columns ? DataGridHeadersVisibility.Column : DataGridHeadersVisibility.None;
  ColumnTitles.Visibility = columns ? Visibility.Visible : Visibility.Collapsed;
  var status = width < 435 ? 103 : width < 628 ? 126 : width < 800 ? 136 : 158;
  StatusColumn.Width = new DataGridLength(status);
  TitleAction.Width = new(viewModel.ShowingSavedList ? 0 : status);
  UpdateIconWidth();
 }

 private void UpdateIconWidth()
 {
  var size = viewModel.UpdatesOnly && viewModel.Plan.Eligible.Count > 0 ? 81 : 59;
  if (IconColumn.Width.Value != size) IconColumn.Width = new DataGridLength(size);
  TitleIcon.Width = new(size);
 }

 private void UpdateSearchShortcut() => SearchShortcut.Visibility =
     !viewModel.CanClearSearch && SearchArea.ActualWidth > 190 ? Visibility.Visible : Visibility.Collapsed;

 private void OnGridViewportChanged(object sender, ScrollChangedEventArgs e)
 {
  // The header lives outside the virtualized rows. Match the actual viewport
  // when the scrollbar appears, disappears or changes width with system scaling.
  if (e.OriginalSource is not ScrollViewer viewer || e.ViewportWidth <= 0 ||
      e.ViewportWidthChange == 0 && e.ExtentHeightChange == 0) return;
  var inset = viewer.ComputedVerticalScrollBarVisibility == Visibility.Visible
      ? Math.Clamp(viewer.ActualWidth - e.ViewportWidth, 0, 40) : 0;
  HeaderCells.Margin = new Thickness(0, 0, inset, 0);
 }

 private void UpdateSortLabels()
 {
  var saved = viewModel.ShowingSavedList;
  Label(ApplicationSort, "Application", AppSortColumn.Name);
  Label(InstalledSort, saved ? "Last seen" : "Installed", AppSortColumn.InstalledVersion);
  Label(AvailableSort, "Available", AppSortColumn.AvailableVersion);
  Label(ActionSort, viewModel.AllApps || activeUpdateProgress is not null ? "Status" : "Action", AppSortColumn.Status);

  void Label(Button button, string label, AppSortColumn column)
  {
   var descending = viewModel.IsSortedBy(column, true);
   var active = descending || viewModel.IsSortedBy(column, false);
   var arrow = descending ? "↓" : "↑";
   var state = active ? ", sorted " + (descending ? "descending" : "ascending") : "";
   var sortName = column == AppSortColumn.Name ? "App name" : label;
   button.Content = active ? $"{label}  {arrow}" : label;
   button.SetResourceReference(ForegroundProperty, active ? "Gold" : "Muted");
   System.Windows.Automation.AutomationProperties.SetName(button,
       "Sort by " + sortName + state);
  }
 }

 private void OnColumnSort(object sender, RoutedEventArgs e)
 {
  if (sender is Button { Tag: string key } && Enum.TryParse<AppSortColumn>(key, out var column))
   viewModel.SetSort(column, viewModel.IsSortedBy(column, false));
 }

 private void OnFilterMenu(object sender, RoutedEventArgs e)
 {
  var menu = FilterButton.ContextMenu;
  menu.PlacementTarget = FilterButton;
  menu.IsOpen = true;
 }

 private void OnFilterOpened(object sender, RoutedEventArgs e)
 {
  foreach (var choice in FilterButton.ContextMenu.Items.OfType<MenuItem>())
   choice.IsChecked = choice.Tag is string key && key == viewModel.SourceFilter.ToString();
 }

 private void OnChooseSource(object sender, RoutedEventArgs e)
 {
  if (sender is MenuItem { Tag: string key } && Enum.TryParse<UpdateSource>(key, out var source))
   viewModel.SourceFilter = source;
 }

 private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
 private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();
 private void OnMaximize(object sender, RoutedEventArgs e)
 {
  if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
  else SystemCommands.MaximizeWindow(this);
 }

 private void UpdateWindowControls()
 {
  var maximized = WindowState == WindowState.Maximized;
  var label = maximized ? "Restore" : "Maximize";
  WindowArea.Margin = new Thickness(maximized ? SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.WindowNonClientFrameThickness.Left : 0);
  MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
  MaximizeButton.ToolTip = label;
  System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, label);
 }

 private async void OnAppDetails(object sender, RoutedEventArgs e)
 {
  if (ModalActive || headerClosing || !viewModel.AreUpdateActionsEnabled || updateModalSessionDepth > 0) return;
  var row = (sender as Button)?.DataContext as AppRow ?? viewModel.SelectedRow;
  if (row is null || !viewModel.VisibleApps.Contains(row)) return;
  var key = MainWindowViewModel.RowKey(row);
  viewModel.SelectedKey = key;
  if (Wide)
  {
   panelClosed = showPlan = false;
   UpdateDetailsVisibility();
   return;
  }
  var now = DateTimeOffset.UtcNow;
  var action = AppDetailsAction.For(row, now);
  var panel = ModalContent.AppDetails(row, now, expected =>
  {
   if (headerClosing || !ReferenceEquals(row, viewModel.SelectedRow)) return;
   if (viewModel.TryGetProductPageUri(key, out var page) && page == expected) OpenUri(expected);
   else _ = ShowErrorAsync("This link is no longer available. Select Check now to check again.");
  });
  if (!await ShowModalAsync(panel) || headerClosing || presentationOnly || IsHarness) return;
  if (!viewModel.CanUseDetailsAction(row, action))
  {
   await ShowErrorAsync("This update has changed. Select Check now to see the latest options.");
   return;
  }
  switch (action.Route)
  {
   case DetailRoute.SelfUpdate: await RunOwnInstallAsync(row); break;
   case DetailRoute.Review:
   case DetailRoute.PublisherSetup: await ReviewAndApplyAppUpdateAsync(row, appUpdates, individualAction: true); break;
   case DetailRoute.Scan: await viewModel.RefreshAsync(); break;
   default: await OpenExternalAsync(row, action); break;
  }
 }
 [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public NativeRect Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Auto)]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
}
