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
  DpiChanged+=(_,_)=>OnMagicSizeChanged(this,null!);
 }
 private bool AllowsMotion=>SystemParameters.ClientAreaAnimation&&!((App)Application.Current).IsHighContrast&&!((App)Application.Current).ReducedMotionPreview;
 private bool CanAnimate=>!headerClosing&&!magicPaused&&IsVisible&&WindowState!=WindowState.Minimized&&AllowsMotion;
 private bool CanAnimateHeader=>CanAnimate&&(IsActive||presentationOnly)&&!ModalLayer.IsVisible
  &&!viewModel.RefreshOperationActive&&!checkingDesktop;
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
  if(surfacePixelWidth==pixelWidth&&surfacePixelHeight==pixelHeight&&surfaceDpiX==dpi.PixelsPerInchX&&surfaceDpiY==dpi.PixelsPerInchY){TraceMagic("surface unchanged; resume");UpdateHeaderMagic();return;}
  surfacePixelWidth=pixelWidth;surfacePixelHeight=pixelHeight;surfaceDpiX=dpi.PixelsPerInchX;surfaceDpiY=dpi.PixelsPerInchY;headerSurfaceRebuilds++;
  TraceMagic("rebuild entered");StopHeaderMagic();NativeConstellation.Children.Clear();magicMotes.Clear();
  headerLights=null;
  // Rasterize the existing sky once per size/DPI. The small moving lights
  // have their own visual, independent of the artwork and the app list.
  if(width>400)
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
    Haze(656,24,382,78,Color.FromArgb(176,68,45,166));
    Haze(846,-8,232,83,Color.FromArgb(165,31,94,169));
    Haze(509,41,160,43,Color.FromArgb(105,110,58,187));
    var trail=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0)};
    // Fade in past the end of the tagline in a snapped window.
    trail.GradientStops.Add(new(Colors.Transparent,Math.Clamp((710-width)/1100,0,.2)));
    trail.GradientStops.Add(new(Color.FromRgb(143,99,255),.25));
    trail.GradientStops.Add(new(Color.FromRgb(255,222,159),.51));
    trail.GradientStops.Add(new(Color.FromRgb(88,212,255),.76));
    trail.GradientStops.Add(new(Colors.Transparent,1));
    for(int i=0;i<22;i++)
    {
     var curve=HeaderLights.Strand(i);
     dc.PushOpacity(i==0?.8:i==21?.28:.035);
     dc.DrawGeometry(null,new Pen(trail,i==0?1:2),curve);
     dc.Pop();
    }
    var random=new Random(739);
    for(var i=0;i<132;i++)
    {
     var x=380+random.NextDouble()*495;var y=random.NextDouble()*74;
     var radius=random.NextDouble()*.9+.2;
     dc.PushOpacity(.14+random.NextDouble()*.54);
     dc.DrawEllipse(Brushes.Lavender,null,new Point(x,y),radius/sx,radius/sy);
     dc.Pop();
    }
    Haze(665,25,40,16,Color.FromArgb(108,255,202,123));
    dc.Pop();
   }
   var bitmap=new RenderTargetBitmap(pixelWidth,pixelHeight,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
   bitmap.Render(visual);bitmap.Freeze();
   NativeConstellation.Children.Add(new Image{Source=bitmap,Width=width,Height=height,Stretch=Stretch.Fill,IsHitTestVisible=false});
   for(var i=0;i<3;i++)
   {
    var size=new[]{3,5,3}[i];
    var star=new System.Windows.Shapes.Path{Data=new EllipseGeometry(new Point(2,2),2,2),
     Fill=i==1?Brushes.LemonChiffon:Brushes.White,Width=size,Height=size,Stretch=Stretch.Fill,Opacity=.45,IsHitTestVisible=false};
    magicMotes.Add(star);Canvas.SetLeft(star,left+span*new[]{.44,.65,.79}[i]-size*.5);Canvas.SetTop(star,height*new[]{.30,.155,.23}[i]);NativeConstellation.Children.Add(star);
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
  if(!IsLoaded||magicRebuildPending||surfacePixelWidth<1||surfacePixelHeight<1)return;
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
