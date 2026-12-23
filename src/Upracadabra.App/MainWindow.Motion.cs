using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Diagnostics;
namespace Upracadabra.App;
public partial class MainWindow
{
 private Storyboard? headerFlourish,refreshRotation;
 private HeaderLights? headerLights;
 private bool inlineIndeterminate;
 private bool AmbientMotionRunning=>headerLights?.Playing==true;
 private bool magicPaused,magicPlayed;
 private bool magicRebuildPending,headerClosing;
 private int surfacePixelWidth,surfacePixelHeight,headerSurfaceRebuilds;
 private double surfaceDpiX,surfaceDpiY;
 private readonly List<System.Windows.Shapes.Path> magicMotes=[];
 private int naturalBegins,naturalCompletions;
 partial void TraceMagic(string action);
 private void InitializeHeaderMagic()
 {
  TraceMagic("initialize");
  Activated+=(_,_)=>UpdateHeaderMagic();
  Deactivated+=(_,_)=>UpdateHeaderMagic();
  ModalLayer.IsVisibleChanged+=(_,_)=>UpdateHeaderMagic();
  StateChanged+=(_,_)=>{TraceMagic("state");UpdateHeaderMagic();UpdateRefreshRotation();UpdateRefreshPresentation();};
  IsVisibleChanged+=(_,_)=>{TraceMagic("visibility");UpdateHeaderMagic();UpdateRefreshRotation();UpdateRefreshPresentation();};
  Loaded+=(_,_)=>{TraceMagic("loaded");OnMagicSizeChanged(this,null!);};
  // Activation and the final scan notification can precede the first paint.
  // Recheck once the surface is actually rendered, without adding a polling timer.
  ContentRendered+=(_,_)=>UpdateHeaderMagic();
  DpiChanged+=(_,_)=>OnMagicSizeChanged(this,null!);
 }
 private bool AllowsMotion=>SystemParameters.ClientAreaAnimation&&!((App)Application.Current).IsHighContrast&&!((App)Application.Current).ReducedMotionPreview;
 private bool CanAnimate=>!headerClosing&&!magicPaused&&IsVisible&&WindowState!=WindowState.Minimized&&AllowsMotion;
 private bool CanAnimateHeader=>CanAnimate&&(IsActive||presentationOnly)&&!ModalLayer.IsVisible
  &&!viewModel.RefreshOperationActive;
 private void SetInlineProgress(double? percent)
 {
  inlineIndeterminate=percent is null;
  AppUpdateProgressBar.Value=percent??0;
  UpdateInlineMotion();
 }
 private void UpdateInlineMotion()=>AppUpdateProgressBar.IsIndeterminate=
  inlineIndeterminate&&AppUpdateProgressBar.Visibility==Visibility.Visible&&CanAnimate;
 private void OnMagicSizeChanged(object sender,SizeChangedEventArgs e)
 {
  if(magicRebuildPending||headerClosing)return;magicRebuildPending=true;TraceMagic("rebuild scheduled");
  Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{magicRebuildPending=false;if(IsLoaded&&!headerClosing)RebuildHeaderSurface();}));
 }
 private void RebuildHeaderSurface()
 {
  var width=Math.Max(1,NativeConstellation.ActualWidth);var height=NativeConstellation.ActualHeight;if(height<1)return;
  var dpi=VisualTreeHelper.GetDpi(this);var pixelWidth=(int)Math.Ceiling(width*dpi.DpiScaleX);var pixelHeight=(int)Math.Ceiling(height*dpi.DpiScaleY);
  if((width<=770||headerLights is not null)&&surfacePixelWidth==pixelWidth&&surfacePixelHeight==pixelHeight&&surfaceDpiX==dpi.PixelsPerInchX&&surfaceDpiY==dpi.PixelsPerInchY){TraceMagic("surface unchanged; resume");UpdateHeaderMagic();return;}
  surfacePixelWidth=pixelWidth;surfacePixelHeight=pixelHeight;surfaceDpiX=dpi.PixelsPerInchX;surfaceDpiY=dpi.PixelsPerInchY;headerSurfaceRebuilds++;
  TraceMagic("rebuild entered");StopHeaderMagic();NativeConstellation.Children.Clear();magicMotes.Clear();
  headerLights=null;
  // Rasterize the existing sky once per size/DPI. The small moving lights
  // have their own visual, independent of the artwork and the app list.
  if(width>770)
  {
   var visual=new DrawingVisual();
   var span=Math.Min(width,2180);
   var left=(width-span)*.5;
   using(var dc=visual.RenderOpen())
   {
    // The sky spans the client area. The glow continues behind the frame.
    // Keep the trail clear of the wordmark on narrow and ultrawide displays.
    var sx=span/1024;
    var sy=height/154;
    dc.PushTransform(new MatrixTransform(sx,0,0,sy,left,0));
    void Haze(double x,double y,double rx,double ry,Color color)
    {
     var brush=new RadialGradientBrush(color,Color.FromArgb(0,color.R,color.G,color.B));
     dc.DrawEllipse(brush,null,new Point(x,y),rx,ry);
    }
    Haze(542,89,196,68,Color.FromArgb(96,98,61,190));
    Haze(722,73,161,72,Color.FromArgb(70,37,86,161));
    var trail = new LinearGradientBrush { StartPoint=new(0,0), EndPoint=new(1,0) };
    trail.GradientStops.Add(new(Colors.Transparent,0));
    trail.GradientStops.Add(new(Color.FromRgb(139,104,253),.25));
    trail.GradientStops.Add(new(Color.FromRgb(177,148,255),.52));
    trail.GradientStops.Add(new(Color.FromRgb(112,164,248),.80));
    trail.GradientStops.Add(new(Colors.Transparent,1));
    var thread = new Pen(trail, 1.15);
    thread.Freeze();
    for (int i=0; i<22; i++)
    {
     dc.PushOpacity(i is 0 or 21 ? .72 : .38);
     dc.DrawGeometry(null,thread,HeaderLights.Strand(i));
     dc.Pop();
    }
    dc.Pop();
   }
   var bitmap=new RenderTargetBitmap(pixelWidth,pixelHeight,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
   bitmap.Render(visual);bitmap.Freeze();
   NativeConstellation.Children.Add(new Image{Source=bitmap,Width=width,Height=height,Stretch=Stretch.Fill,IsHitTestVisible=false});
   for(var i=0;i<3;i++)
   {
    var size=new[]{2,3,2}[i];
    var star=new System.Windows.Shapes.Path{Data=new EllipseGeometry(new Point(2,2),2,2),
     Fill=i==1?Brushes.LemonChiffon:Brushes.White,Width=size,Height=size,Stretch=Stretch.Fill,Opacity=.45,IsHitTestVisible=false};
    magicMotes.Add(star);Canvas.SetLeft(star,left+span*new[]{.47,.585,.715}[i]-size*.5);Canvas.SetTop(star,height*new[]{.40,.27,.45}[i]);NativeConstellation.Children.Add(star);
   }
   headerLights=new HeaderLights(width,height,(width-Workspace.ActualWidth)*.5,Wordmark.ActualWidth,magicMotes);
   NativeConstellation.Children.Insert(1,headerLights);
  }
  TraceMagic("rebuild completed");UpdateHeaderMagic();
 }
 private void UpdateHeaderMagic()
 {
  UpdateInlineMotion();
  activeUpdateProgress?.SetMotion(MonitorMotion);
  if(!CanAnimateHeader){StopHeaderMagic();return;}
  if(!IsLoaded||magicRebuildPending)return;
  if(headerLights is null && NativeConstellation is { ActualWidth: > 770, ActualHeight: >= 1, IsVisible: true })
  {
   OnMagicSizeChanged(this,null!);
   return;
  }
  if(surfacePixelWidth<1||surfacePixelHeight<1)return;
  if(AmbientMotionRunning||headerFlourish is not null)return;
  headerLights?.Play();
  if(!magicPlayed)
  {
   magicPlayed=true;headerFlourish=new Storyboard();
   var glow=new DoubleAnimation(.62,1,TimeSpan.FromMilliseconds(750)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
   Storyboard.SetTarget(glow,ApprovedHeaderArtwork);
   Storyboard.SetTargetProperty(glow,new PropertyPath(OpacityProperty));
   headerFlourish.Children.Add(glow);
  }
  if(headerFlourish is not null){var flourish=headerFlourish;flourish.Completed+=(_,_)=>{if(!ReferenceEquals(headerFlourish,flourish))return;headerFlourish=null;naturalCompletions++;flourish.Remove(this);RestoreHeaderArtwork();TraceMagic("flourish completed");};naturalBegins++;TraceMagic("flourish begin");flourish.Begin(this,true);}
 }
 private void StopHeaderMagic()
 {
  if(headerFlourish is not null)TraceMagic("flourish stopped");
  headerLights?.Clear();
  headerFlourish?.Remove(this);headerFlourish=null;RestoreHeaderArtwork();
 }
 private void RestoreHeaderArtwork(){ApprovedHeaderArtwork.Opacity=1;}
 private void OnPauseMagic(object sender,RoutedEventArgs e){magicPaused=!magicPaused;UpdateHeaderMagic();UpdateRefreshRotation();UpdateRefreshPresentation();}
 private void UpdateRefreshRotation()
 {
  if(viewModel.RefreshOperationActive||!viewModel.IsRefreshing||!CanAnimate){StopRefreshRotation();return;}if(refreshRotation is not null)return;
  refreshRotation=new Storyboard();Timeline.SetDesiredFrameRate(refreshRotation,15);var spin=new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.1)){RepeatBehavior=RepeatBehavior.Forever};Storyboard.SetTarget(spin,RefreshGlyph);Storyboard.SetTargetProperty(spin,new PropertyPath("(0).(1)",UIElement.RenderTransformProperty,RotateTransform.AngleProperty));refreshRotation.Children.Add(spin);refreshRotation.Begin(this,true);
 }
 private void StopRefreshRotation(){refreshRotation?.Remove(this);refreshRotation=null;}
}
