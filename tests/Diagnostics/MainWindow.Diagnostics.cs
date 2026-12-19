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
 private Task RunSmokeAsync()=>((App)Application.Current).OwnerRegressionProbe?RunOwnerRegressionDiagnosticAsync():((App)Application.Current).OwnerAcceptanceProbe?RunOwnerAcceptanceDiagnosticAsync():((App)Application.Current).DialogDesignPreview?RunDialogDesignPreviewAsync():((App)Application.Current).OwnerSurfaceProbe?RunOwnerSurfaceDiagnosticAsync():((App)Application.Current).ProviderUiProbe?RunProviderUiDiagnosticAsync():((App)Application.Current).RefinementProbe?RunRefinementDiagnosticAsync():((App)Application.Current).OwnHandoffProbe?RunOwnHandoffDiagnosticAsync():((App)Application.Current).MotionProbe?RunMotionProbeAsync():RunMockupSmokeAsync();
 internal static void SaveWindowScreenshot(Window window,string path,double scale=1)
 {
  window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth*scale),(int)Math.Ceiling(window.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
  var drawing=new DrawingVisual();using(var context=drawing.RenderOpen())context.DrawRectangle(window.Background,null,new Rect(0,0,window.ActualWidth,window.ActualHeight));bitmap.Render(drawing);bitmap.Render(window);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);
 }
 private void SaveScreenshot(string path)=>SaveWindowScreenshot(this,path);
}
