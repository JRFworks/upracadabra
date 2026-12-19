using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Presentation;
namespace Upracadabra.App;
public partial class MainWindow
{
 private readonly DetailsSizingPolicy detailsSizing=new();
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
 private double AvailableDetailsHeight()=>Math.Max(MinHeight,CurrentWorkArea().Bottom-(double.IsNaN(Top)?CurrentWorkArea().Top:Top)-8);
 private async void OnDetailsExpanded(object sender,RoutedEventArgs e)
 {
  if(!viewModel.HasVisibleSelection){DetailsExpander.IsExpanded=false;return;}
  var available=AvailableDetailsHeight()-ActualHeight;
  if(WindowState!=WindowState.Normal||available<131)
  {
   DetailsExpander.IsExpanded=false;var row=viewModel.SelectedRow;if(row is null||ModalActive)return;
   var content=new ModalContent("Application details",no:"Close",confirmation:false){PreferredWidth=560,PreferredHeight=420};content.Add("Loading details.");var show=ShowModalAsync(content);
   try
   {
    var text=await Task.Run(()=>RowDetailsFormatter.Format(row));
    content.Body.Children.Clear();
    content.Add(RowDetailsFormatter.Summary(row,DateTimeOffset.UtcNow));
    if(row.Related.Count>0)
     content.Body.Children.Add(new Expander{Header=RowDetailsFormatter.RelatedHeading(row),Margin=new(0,10,0,0),IsExpanded=true,
         Content=new TextBlock{Text=RowDetailsFormatter.RelatedText(row),TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=22}});
    content.Body.Children.Add(new Expander{Header="Technical details",Margin=new(0,10,0,0),
        Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=12}});
    content.Actions.Children.Insert(0,ModalContent.CopyButton("Copy technical details",()=>text));
   }
   catch{content.Body.Children.Clear();content.Add("Details could not be prepared. Select the app again.");}
   await show;return;
  }
  // Reserve the same heading strip height in both states. Grow by the actual panel extent,
  // reducing only its own viewport at the screen edge; never borrow height from the table.
  var stripBefore=DetailsStrip.ActualHeight;UpdateDetailsVisibility();
  var height=132+Math.Min(viewModel.SelectedRow?.Related.Count??0,4)*22;
  DetailsScroll.Height=height;
  DetailsStrip.Measure(new Size(DetailsStrip.ActualWidth,double.PositiveInfinity));DetailsPanel.Measure(new Size(ParentSurface.ActualWidth,double.PositiveInfinity));
  var stripGrowth=Math.Max(0,DetailsStrip.DesiredSize.Height-DetailsStrip.Margin.Top-DetailsStrip.Margin.Bottom-stripBefore);
  var requested=DetailsPanel.DesiredSize.Height+stripGrowth;var growth=Math.Min(requested,available);DetailsScroll.Height=Math.Max(0,height-(requested-growth));
  var target=detailsSizing.Expand(ActualHeight,MinHeight,AvailableDetailsHeight(),growth,false);Height=target;UpdateDetailsVisibility();
 }
 private void OnDetailsCollapsed(object sender,RoutedEventArgs e){var target=detailsSizing.Collapse(WindowState==WindowState.Normal?ActualHeight:RestoreBounds.Height,MinHeight,AvailableDetailsHeight(),WindowState!=WindowState.Normal);if(WindowState==WindowState.Normal)Height=target;UpdateDetailsVisibility();}
 private void OnDetailsWindowStateChanged(){if(viewModel.RefreshOperationActive)return;if(WindowState==WindowState.Normal){var restored=RestoreBounds.Height>0?RestoreBounds.Height:Height;Height=detailsSizing.Restore(restored,MinHeight,AvailableDetailsHeight());}}
 private CancellationTokenSource? detailsCancellation;private AppRow? detailsRow;
 private void UpdateDetailsVisibility()
 {
  if(viewModel is null||viewModel.RefreshOperationActive)return;var selected=viewModel.HasVisibleSelection;DetailsExpander.IsEnabled=selected;DetailsExpander.Visibility=selected?Visibility.Visible:Visibility.Collapsed;
  if(!selected&&DetailsExpander.IsExpanded)DetailsExpander.IsExpanded=false;var expanded=DetailsExpander.IsExpanded&&selected;DetailsExpander.Header=expanded?"Hide details":"App details";
  DetailsPanel.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;CopyApplicationDetailsButton.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
  if(!expanded){detailsCancellation?.Cancel();detailsRow=null;CopyApplicationDetailsButton.IsEnabled=false;return;}
  var row=viewModel.SelectedRow;if(row is null||ReferenceEquals(detailsRow,row))return;detailsCancellation?.Cancel();detailsCancellation?.Dispose();detailsCancellation=new();detailsRow=row;CopyApplicationDetailsButton.IsEnabled=false;MainDetailsText.Text="Loading details…";
  TechnicalDetails.IsExpanded=false;
  RelatedDetails.Visibility=row.Related.Count>0?Visibility.Visible:Visibility.Collapsed;
  RelatedDetails.IsExpanded=row.Related.Count>0;
  RelatedDetails.Header=RowDetailsFormatter.RelatedHeading(row);
  RelatedText.Text=RowDetailsFormatter.RelatedText(row);
  DetailsScroll.ScrollToTop();
  var now=DateTimeOffset.UtcNow;
  DetailsTitle.Text=RowPresentation.Title(row,now);
  DetailsSummary.Text=RowDetailsFormatter.NextStep(row,now);
  _=FormatSelectedDetailsAsync(row,detailsCancellation.Token);
 }
 private async Task FormatSelectedDetailsAsync(AppRow row,CancellationToken ct)
 {
  try{var text=await Task.Run(()=>RowDetailsFormatter.Format(row),ct);if(ct.IsCancellationRequested||!ReferenceEquals(detailsRow,row)||!ReferenceEquals(viewModel.SelectedRow,row)||!DetailsExpander.IsExpanded)return;MainDetailsText.Text=text;CopyApplicationDetailsButton.IsEnabled=true;CopyApplicationDetailsButton.ToolTip="Copy technical details";}
  catch(OperationCanceledException){}catch(Exception){if(!ct.IsCancellationRequested&&ReferenceEquals(detailsRow,row))MainDetailsText.Text="Details could not be prepared. Select the application again.";}
 }
 private void OnCopyApplicationDetails(object sender,RoutedEventArgs e)
 {e.Handled=true;if(!CopyApplicationDetailsButton.IsEnabled||!ReferenceEquals(detailsRow,viewModel.SelectedRow))return;ModalContent.TryCopy(CopyApplicationDetailsButton,()=>MainDetailsText.Text);}

 [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public NativeRect Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Auto)]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
}
