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

 private void OnSurfaceSizeChanged(object sender,SizeChangedEventArgs e)
 {
  var size=e.NewSize;
  var gutter=Math.Clamp(Math.Round((size.Width-1000)*.08+24),12,152);
  // Grow the artwork gradually so a taller window never loses a row at a breakpoint.
  var space=Math.Clamp(Math.Min((size.Height-600)/220,(size.Width-760)/180),0,1);
  Workspace.Margin=new Thickness(gutter,0,gutter,10+Math.Round(10*space));
  Masthead.Height=new GridLength(88+Math.Round(28*space));
  Wordmark.Height=80+Math.Round(20*space);
  // Keep the tagline at 11 DIPs even when the artwork scales down.
  WordmarkTagline.FontSize=11*LogoStage.Height/Wordmark.Height;
  NativeConstellation.Height=140+Math.Round(52*space);
 }

 private void OnToolbarSizeChanged(object sender,SizeChangedEventArgs e)
 {
  // Leave space for both actions, the tab counts and a usable search field.
  var stack=e.NewSize.Width<705;
  Grid.SetRow(ViewTabs,stack?1:0);
  Grid.SetColumnSpan(ViewTabs,stack?3:1);
  Grid.SetColumn(SearchArea,stack?0:1);
  Grid.SetColumnSpan(SearchArea,stack?2:1);
  SearchArea.Margin=stack?new Thickness(0,12,10,0):new Thickness(18,0,10,0);
  SearchField.MaxWidth=stack?double.PositiveInfinity:340;
  ScanActions.Margin=stack?new Thickness(0,12,0,0):new Thickness();
 }

 private void OnListSizeChanged(object sender,SizeChangedEventArgs e)
 {
  // Use the list's allocated width, including when Windows moves it to another DPI.
  ApplicationsGrid.HeadersVisibility=e.NewSize.Width<900?DataGridHeadersVisibility.None:DataGridHeadersVisibility.Column;
 }
 private void UpdateDetailsVisibility()
 {
  if(viewModel is null || viewModel.RefreshOperationActive) return;
  AppDetailsButton.Visibility = viewModel.HasVisibleSelection ? Visibility.Visible : Visibility.Collapsed;
  AppDetailsButton.IsEnabled = viewModel.AreUpdateActionsEnabled;
 }

 private async void OnAppDetails(object sender, RoutedEventArgs e)
 {
  if (ModalActive || headerClosing || !viewModel.AreUpdateActionsEnabled || updateModalSessionDepth > 0) return;
  var row = (sender as Button)?.DataContext as AppRow ?? viewModel.SelectedRow;
  if (row is null || !viewModel.VisibleApps.Contains(row)) return;
  var key = MainWindowViewModel.RowKey(row);
  viewModel.SelectedKey = key;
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
   case DetailRoute.Review: await ReviewAndApplyAppUpdateAsync(row, appUpdates); break;
   case DetailRoute.Scan: await viewModel.RefreshAsync(); break;
   case DetailRoute.Settings:
    if (viewModel.Options.CheckStore && !viewModel.DesktopStoreEnabled) await ConfigureStoreAsync();
    else OnSettings(this, new());
    break;
   default: OpenExternal(action); break;
  }
 }
 [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public NativeRect Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Auto)]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
}
