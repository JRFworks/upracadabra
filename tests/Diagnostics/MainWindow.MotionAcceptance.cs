using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
namespace Upracadabra.App;
public partial class MainWindow
{
 private async Task RunMotionProbeAsync()
 {
  var directory=smokeDirectory!;Directory.CreateDirectory(directory);
  try
  {
   var now=DateTimeOffset.UtcNow;viewModel.SetSnapshot(new(MockupRows(),[],now,now,true));await Task.Delay(3500);
   var samples=new List<object>();var star=magicMotes[1];var initial=star.Opacity;
   async Task Sample(string state)
   {
    // Observe a dot that moves on the same callback as both lights. A separate
    // rendering subscription here would change the timing under measurement.
    var changes=new List<double>(350);
    var opacity=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(OpacityProperty,star.GetType());
    using var process=System.Diagnostics.Process.GetCurrentProcess();
    var watch=new System.Diagnostics.Stopwatch();
    void Frame(object? sender,EventArgs args)=>changes.Add(watch.Elapsed.TotalMilliseconds);
    opacity.AddValueChanged(star,Frame);
    try
    {
     var cpu=process.TotalProcessorTime;
     var allocated=GC.GetTotalAllocatedBytes(false);
     watch.Start();
     await Task.Delay(3500);
     watch.Stop();
     var bytes=GC.GetTotalAllocatedBytes(false)-allocated;
     process.Refresh();
     double used=(process.TotalProcessorTime-cpu).TotalMilliseconds;
     var gaps=changes.Zip(changes.Skip(1),(a,b)=>b-a).Order().ToArray();
     double Percentile(double p)=>gaps.Length==0?0:gaps[(int)((gaps.Length-1)*p)];
     samples.Add(new{State=state,OneCorePercent=used/watch.Elapsed.TotalMilliseconds*100,Clocks=AmbientMotionRunning,
       ChangesPerSecond=changes.Count/watch.Elapsed.TotalSeconds,MedianGapMs=Percentile(.5),P95GapMs=Percentile(.95),
       MaxGapMs=Percentile(1),ManagedBytesPerSecond=bytes/watch.Elapsed.TotalSeconds});
    }
    finally { opacity.RemoveValueChanged(star,Frame); }
   }
   await Sample("visible motion with rows");var moved=star.Opacity!=initial;SaveScreenshot(Path.Combine(directory,"native-window-final.png"));
   magicPaused=true;UpdateHeaderMagic();await Sample("paused");magicPaused=false;UpdateHeaderMagic();WindowState=WindowState.Minimized;await Sample("minimized");WindowState=WindowState.Normal;
   var motionRebuilds=headerSurfaceRebuilds;
   await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);var baseline=Height;
   viewModel.SelectedKey=MainWindowViewModel.RowKey(viewModel.VisibleApps[0]);await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
   AppDetailsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);WindowState=WindowState.Maximized;await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
   CompleteModal(false);WindowState=WindowState.Normal;await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);var restoredHeight=Height;var restoresIntent=Math.Abs(restoredHeight-baseline)<2;
   File.WriteAllText(Path.Combine(directory,"motion-performance.json"),JsonSerializer.Serialize(new{Passed=moved&&motionRebuilds==1&&restoresIntent,ParticleBrightnessChanged=moved,HeaderSurfaceRebuilds=motionRebuilds,TotalSurfaceRebuildsIncludingResize=headerSurfaceRebuilds,MaximizedCollapseRestoresHeight=restoresIntent,HeightBeforeDetails=baseline,HeightAfterRestore=restoredHeight,AmbientElements=magicMotes.Count,Motion="WPF rendering",CycleSeconds=HeaderLights.Cycle,RenderTier=RenderCapability.Tier>>16,ActualDpi=VisualTreeHelper.GetDpi(this).DpiScaleX,Samples=samples,RealWinGetMutationCalls=0,StaticSurface="Native drawing rasterized once per size/DPI change"},new JsonSerializerOptions{WriteIndented=true}));
  }
  catch(Exception error){File.WriteAllText(Path.Combine(directory,"motion-error.json"),error.ToString());}
  finally{Close();}
 }
}
