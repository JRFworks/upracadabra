using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
 private async Task RunOwnerRegressionDiagnosticAsync()
 {
  var directory=smokeDirectory!;Directory.CreateDirectory(directory);var checks=new List<string>();
  void Check(bool value,string label)=>checks.Add((value?"PASS: ":"FAIL: ")+label);
  async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
  async Task<bool> Wait(Func<bool> test){var sw=Stopwatch.StartNew();while(!test()&&sw.Elapsed<TimeSpan.FromSeconds(7))await Task.Delay(20);return test();}
  IEnumerable<DependencyObject> Children(DependencyObject node){yield return node;for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)foreach(var item in Children(VisualTreeHelper.GetChild(node,i)))yield return item;}
  var writer=ModalContent.WriteClipboard;var actualWrites=0;ModalContent.WriteClipboard=text=>{Clipboard.SetText(text);actualWrites++;};Window? copyHost=null;ToolTip? hover=null;
  void Crash(object sender,System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args){Check(false,"No unhandled UI exception: "+args.Exception.GetType().Name+" "+args.Exception.Message);args.Handled=true;}
  Application.Current.DispatcherUnhandledException+=Crash;
  try
  {
   viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await Idle();
   var copy=ModalContent.CopyButton("Copy regression fixture",()=>"Upracadabra clipboard regression fixture");
   copyHost=new Window{Title="Upracadabra clipboard boundary validation",Width=320,Height=160,Content=copy,Topmost=true,ShowInTaskbar=false};copyHost.Show();copyHost.Activate();await Idle();
   hover=new ToolTip{PlacementTarget=copy,StaysOpen=true};hover.SetBinding(ContentControl.ContentProperty,new Binding("ToolTip"){Source=copy});hover.IsOpen=true;await Idle();
   try{copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(AutomationProperties.GetItemStatus(copy)=="Copied","Real WPF clipboard copy succeeds while the default hover tooltip is open");}
   catch(Exception error){Check(false,"Real hover/clipboard boundary: "+error.GetType().Name+" "+error.Message);}
   hover.IsOpen=false;BindingOperations.ClearBinding(hover,ContentControl.ContentProperty);hover=null;await Idle();
   var keyboardWrites=actualWrites;copy.Focus();var source=PresentationSource.FromVisual(copy)!;
   copy.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Space){RoutedEvent=Keyboard.KeyDownEvent});
   copy.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Space){RoutedEvent=Keyboard.KeyUpEvent});await Idle();
   Check(actualWrites>keyboardWrites&&AutomationProperties.GetItemStatus(copy)=="Copied","Keyboard Space copies through the actual WPF button");
   var mouseWrites=actualWrites;var point=copy.PointToScreen(new Point(copy.ActualWidth/2,copy.ActualHeight/2));SetCursorPos((int)point.X,(int)point.Y);mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);await Task.Delay(120);await Idle();
   Check(actualWrites>mouseWrites&&AutomationProperties.GetItemStatus(copy)=="Copied","Mouse copies through the actual WPF button");
   using var locked=new ManualResetEventSlim();using var release=new ManualResetEventSlim();bool held=false;
   var locker=new Thread(()=>{held=OpenClipboard(IntPtr.Zero);locked.Set();if(held){release.Wait(TimeSpan.FromSeconds(5));CloseClipboard();}});locker.SetApartmentState(ApartmentState.STA);locker.Start();locked.Wait(TimeSpan.FromSeconds(2));
   try{Check(held,"Contention fixture owns the real Windows clipboard");copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(AutomationProperties.GetItemStatus(copy)!="Copied","Clipboard contention never claims Copied");}
   finally{release.Set();locker.Join(2000);}
   copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(AutomationProperties.GetItemStatus(copy)=="Copied","Actual clipboard retry succeeds after contention ends");
   await Task.Run(()=>ModalContent.TryCopy(copy,()=>"Upracadabra worker-to-STA clipboard fixture"));Check(AutomationProperties.GetItemStatus(copy)=="Copied","Worker invocation marshals actual clipboard access to WPF STA");
   ModalContent.WriteClipboard=_=>throw new ThreadStateException("Controlled STA failure");
   try{copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(AutomationProperties.GetItemStatus(copy)!="Copied","STA failure is contained and never claims Copied");}catch(Exception error){Check(false,"STA exception escaped: "+error.GetType().Name);}
   ModalContent.WriteClipboard=writer;copyHost.Close();copyHost=null;
   var row=viewModel.DetectedUpdates[0];var stale=row with{IsStale=true};var converter=new RowConverter();
   var arrow=converter.Convert(stale,typeof(Visibility),"NewerVisible",System.Globalization.CultureInfo.InvariantCulture);
   var available=converter.Convert(stale,typeof(Visibility),"AvailableVisible",System.Globalization.CultureInfo.InvariantCulture);
   var action=converter.Convert(stale,typeof(Visibility),"ApplyVisible",System.Globalization.CultureInfo.InvariantCulture);
   Check(Equals(arrow,Visibility.Collapsed)&&Equals(available,Visibility.Collapsed)&&Equals(action,Visibility.Collapsed),"Cached stale row publishes no fresh arrow/version/action before its current snapshot");
   foreach(var bulk in new[]{false,true})
   {
    AppUpdateBanner.Visibility=Visibility.Collapsed;AppUpdateMessage.Text="";var backend=new OwnerAcceptanceBackend();
    var flow=bulk?ReviewAndApplyBatchAsync(new(backend)):ReviewAndApplyAppUpdateAsync(row,new(backend));
    await Wait(()=>ModalActive);await Idle();
    Check(backend.Prepares==0&&backend.Applies==0,"Confirmation precedes all preparation: "+bulk);
    Check(!AppUpdateBanner.IsVisible&&!AppUpdateProgressBar.IsVisible,"No main progress before Yes: "+bulk);
    CompleteModal(false);await flow.WaitAsync(TimeSpan.FromSeconds(8));await Idle();
    Check(backend.Prepares==0&&backend.Applies==0&&!AppUpdateBanner.IsVisible&&string.IsNullOrEmpty(AppUpdateMessage.Text),"No closes silently without preparation or canceled result: "+bulk);
   }
   var about=ShowAboutAsync();await Wait(()=>ModalActive);await Idle();
   Check(AutomationProperties.GetName(currentModal!)=="About Upracadabra!"&&!Children(currentModal!).OfType<TextBlock>().Any(x=>x.IsVisible&&x.Text=="About Upracadabra!"),"About has an accessible name and no duplicate visible heading");SaveWindowScreenshot(this,Path.Combine(directory,"about.png"));CompleteModal(false);await about;
   var failure=new AppUpdateResult(false,"Installer finished; the original installation could not be verified as updated. A changed ProductCode or side-by-side installation needs a fresh review. Refresh to check again.","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};
   var outcome=new BatchUpdateResult([new(row,BatchItemDisposition.FinishedUnverified,failure.Message,failure)],1,false);PresentInlineResult(outcome);await Idle();
   var center=AppUpdateMessage.TranslatePoint(new(0,AppUpdateMessage.ActualHeight/2),this).Y;var filter=UpdatesToggle.TranslatePoint(new(0,UpdatesToggle.ActualHeight/2),this).Y;
   Check(Math.Abs(center-filter)<2,"Message without progress aligns with filters on one row");
   Check(AppUpdateMessage.Foreground is SolidColorBrush foreground&&foreground.Color!=((SolidColorBrush)UpdatesToggle.Foreground).Color,"Inline feedback is visually distinct from filter labels");
   Check(AppUpdateMessage.Text.Length<=row.Installed.Name.Length+65,"Primary post-verification message is short");SaveWindowScreenshot(this,Path.Combine(directory,"inline-result.png"));
   var details=ShowResultsAsync(outcome);await Wait(()=>ModalActive);await Idle();var card=currentModal!.Body.Children.OfType<UpdateAppCard>().Single();
   card.Disclosure.IsChecked=true;card.Technical.IsExpanded=true;await Idle();
   var box=card.TechnicalBody;var button=Children(currentModal!).OfType<Button>().Single(x=>AutomationProperties.GetName(x)=="Copy update details");var pos=button.TranslatePoint(new(0,0),box);
   Check(pos.X>=0&&pos.Y>=0&&pos.X+button.ActualWidth<=box.ActualWidth+1&&pos.Y+button.ActualHeight<=box.ActualHeight+1,"Small copy button is inside the displayed details area");
   Check(button.ActualWidth<=28&&button.ActualHeight<=28,"Details copy icon has a compact target");
   SaveWindowScreenshot(this,Path.Combine(directory,"details.png"));CompleteModal(false);await details;
   var clean=new AppUpdateResult(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
   PresentInlineResult(new([new(row,BatchItemDisposition.Cancelled,clean.Message,clean)],0,true));
   Check(await Wait(()=>!AppUpdateBanner.IsVisible),"Noncritical inline result expires without moving the reserved row");
  }
  catch(Exception error){Check(false,"Diagnostic: "+error.GetType().Name+" "+error.Message);CompleteModal(false);}
  finally
  {
   hover?.SetCurrentValue(System.Windows.Controls.ToolTip.IsOpenProperty,false);copyHost?.Close();ModalContent.WriteClipboard=writer;Application.Current.DispatcherUnhandledException-=Crash;
   File.WriteAllText(Path.Combine(directory,"owner-regressions.json"),JsonSerializer.Serialize(new{passed=checks.All(x=>x.StartsWith("PASS:")),checks,realClipboardWrites=true,realUpgradeCalls=0,realInstallerCalls=0,ownerJournalChanged=false},new JsonSerializerOptions{WriteIndented=true}));Application.Current.Shutdown(checks.Any(x=>x.StartsWith("FAIL:"))?2:0);
  }
 }
 [DllImport("user32.dll")]private static extern bool OpenClipboard(IntPtr owner);
 [DllImport("user32.dll")]private static extern bool CloseClipboard();
 [DllImport("user32.dll")]private static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")]private static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
}
