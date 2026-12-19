using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Diagnostics;
namespace Upracadabra.App;
public partial class MainWindow
{
 private readonly Stopwatch naturalWatch=Stopwatch.StartNew();
 private readonly List<object> naturalMagicTrace=[];
 partial void TraceMagic(string action)
 {if(smokeDirectory is not null&&naturalMagicTrace.Count<128)naturalMagicTrace.Add(new{Action=action,Milliseconds=naturalWatch.ElapsedMilliseconds,IsLoaded,IsVisible,MotionAllowed=AllowsMotion,magicPaused,magicPlayed,magicRebuildPending,SurfaceWidth=surfacePixelWidth,SurfaceHeight=surfacePixelHeight,headerSurfaceRebuilds,ActiveFlourish=headerFlourish is not null,WordmarkOpacity=ApprovedHeaderArtwork.Opacity});}
}
