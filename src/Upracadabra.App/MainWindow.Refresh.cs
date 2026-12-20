using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
namespace Upracadabra.App;
public partial class MainWindow
{
 private RefreshContent? refreshContent;
 private IInputElement? refreshInvoker;
 private bool refreshProjectionHeld;
 private BindingBase? refreshItemsBinding;
 private TaskCompletionSource modalHostChanged=new(TaskCreationOptions.RunContinuationsAsynchronously);
 private void SignalModalHost(){var previous=modalHostChanged;modalHostChanged=new(TaskCreationOptions.RunContinuationsAsynchronously);previous.TrySetResult();}
 private void UpdateRefreshPresentation()
 {
  if(checkingDesktop && !headerClosing && !ModalActive)
  {
   if(refreshContent is null)
   {
    refreshInvoker=Keyboard.FocusedElement;
    refreshContent=new(()=>desktopStoreCancellation?.Cancel(),()=>viewModel.DesktopTally);
    ParentSurface.IsEnabled=false;
    ModalPresenter.Content=refreshContent;
    ModalLayer.Visibility=Visibility.Visible;
    refreshContent.CancelButton.Focus();
   }
   refreshContent.Update("Checking desktop apps with Microsoft Store...",desktopStoreCancellation?.IsCancellationRequested==false,
    CanAnimate);
   return;
  }
  if(viewModel.RefreshOperationActive&&!headerClosing)
  {
   if(!refreshProjectionHeld)
   {
    refreshProjectionHeld=true;refreshInvoker=Keyboard.FocusedElement;
    var items=ApplicationsGrid.ItemsSource;refreshItemsBinding=BindingOperations.GetBindingBase(ApplicationsGrid,ItemsControl.ItemsSourceProperty);
    ApplicationsGrid.ItemsSource=items; // Replace binding with the same value without an intermediate empty projection.
    pendingSelectionProjection?.Abort();inlineMessageTimer.Stop();AppUpdateBanner.Visibility=Visibility.Collapsed;AppUpdateMessage.Text="";BatchResultsButton.Visibility=Visibility.Collapsed;
    AppUpdateProgressBar.Visibility=Visibility.Collapsed;CancelAppUpdateButton.Visibility=Visibility.Collapsed;
   }
   if(activeUpdateProgress is {Checking:true} monitor)
   {
    AppUpdateMessage.Text=monitor.Stop.IsEnabled?"Checking installed versions…":"Stopping the check…";
    CancelAppUpdateButton.Visibility=monitor.Hidden?Visibility.Visible:Visibility.Collapsed;
    UpdateProgressBanner(monitor);
    return;
   }
   if(refreshContent is null&&!ModalActive&&updateModalSessionDepth==0&&!viewModel.IsUpdatingApp)
   {
    refreshContent=new(viewModel.CancelRefresh,()=>viewModel.CurrentTally);ParentSurface.IsEnabled=false;ModalPresenter.Content=refreshContent;ModalLayer.Visibility=Visibility.Visible;
    var owned=refreshContent;_=Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(refreshContent,owned)&&ReferenceEquals(ModalPresenter.Content,owned)&&!headerClosing){FocusCue.SetKeyboardMode(this,true);owned.CancelButton.Focus();}},System.Windows.Threading.DispatcherPriority.Input);
   }
   refreshContent?.Update(viewModel.RefreshPhaseMessage,viewModel.CanCancelRefresh,CanAnimate&&!viewModel.NativeReadsPaused,
    viewModel.DesktopPreview);
   StopRefreshRotation();return;
  }
  var ended=refreshContent;refreshContent=null;ended?.Stop();
  if(ended is not null&&ReferenceEquals(ModalPresenter.Content,ended))
  {ModalPresenter.Content=null;ModalLayer.Visibility=Visibility.Collapsed;ParentSurface.IsEnabled=true;SignalModalHost();}
  if(refreshProjectionHeld)
  {
   refreshProjectionHeld=false;
   projectingSelection=true;
   try{if(refreshItemsBinding is not null)BindingOperations.SetBinding(ApplicationsGrid,ItemsControl.ItemsSourceProperty,refreshItemsBinding);else ApplicationsGrid.ItemsSource=viewModel.VisibleApps;
    ApplicationsGrid.SelectedItem=viewModel.VisibleApps.FirstOrDefault(row=>MainWindowViewModel.RowKey(row)==viewModel.SelectedKey);projectedItemsSource=ApplicationsGrid.ItemsSource;}
   finally{projectingSelection=false;refreshItemsBinding=null;}
   UpdateDetailsVisibility();if(!headerClosing)UpdateOwnPrompt();if(!headerClosing&&lastBatchResult is not null&&!viewModel.IsUpdatingApp)PresentInlineResult(lastBatchResult);
  }
  var invoker=refreshInvoker;refreshInvoker=null;
  if(ended is not null&&!headerClosing&&!ModalActive&&ModalPresenter.Content is null)
  {if(viewModel.CanRetryScan){RetryScanButton.Visibility=Visibility.Visible;RetryScanButton.Focus();}else if(invoker is UIElement{IsVisible:true,IsEnabled:true,Focusable:true} element)element.Focus();else RefreshButton.Focus();}
 }
 private bool HandleRefreshKey(KeyEventArgs e)
 {
  if(refreshContent is null)return false;
  if(e.Key==Key.Escape){e.Handled=true;if(checkingDesktop)desktopStoreCancellation?.Cancel();else viewModel.CancelRefresh();}
  else if(e.Key==Key.Tab){e.Handled=true;refreshContent.CancelButton.Focus();}
  else if(e.Key==Key.Enter&&refreshContent.CancelButton.IsEnabled){e.Handled=true;if(checkingDesktop)desktopStoreCancellation?.Cancel();else viewModel.CancelRefresh();}
  else if(e.Key is Key.F5 or Key.F||e.SystemKey==Key.A)e.Handled=true;
  return true;
 }
}
